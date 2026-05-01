using System;
using System.Collections.Concurrent;
using System.Threading;
using UnityEngine;

/// <summary>
/// Decodes H.264 Annex-B keyframes using Android MediaCodec hardware decoder.
/// Uses the modern getInputBuffer/getOutputBuffer API (Android 5.0+).
/// Each frame is an independent IDR so no reference tracking is needed.
/// </summary>
internal sealed class H264DecodeStrategy : IFrameDecodeStrategy
{
    private readonly int maxPending;
    private readonly ConcurrentQueue<byte[]> pendingFrames = new ConcurrentQueue<byte[]>();
    private FrameDecodeContext context;
    private int pendingCount;
    private Thread decodeThread;
    private volatile bool running;
    private readonly AutoResetEvent signal = new AutoResetEvent(false);

#if UNITY_ANDROID && !UNITY_EDITOR
    private AndroidJavaObject mediaCodec;
    private bool codecReady;
    private readonly object codecLock = new object();
    private int lastWidth;
    private int lastHeight;
#endif

    public H264DecodeStrategy(int maxPendingQueue)
    {
        maxPending = Mathf.Max(1, maxPendingQueue);
    }

    public void Initialize(FrameDecodeContext ctx)
    {
        context = ctx ?? throw new ArgumentNullException(nameof(ctx));
        running = true;
        decodeThread = new Thread(DecodeLoop)
        {
            IsBackground = true,
            Name = "H264DecodeWorker"
        };
        decodeThread.Start();
    }

    public bool TryHandleUpload(byte[] payload)
    {
        if (context == null || payload == null || payload.Length == 0)
            return false;

        var copy = new byte[payload.Length];
        Buffer.BlockCopy(payload, 0, copy, 0, payload.Length);

        pendingFrames.Enqueue(copy);
        int count = Interlocked.Increment(ref pendingCount);
        context.Profiler.ObservePendingDepth(count);

        if (count > maxPending)
        {
            if (pendingFrames.TryDequeue(out _))
            {
                Interlocked.Decrement(ref pendingCount);
                context.Profiler.RecordFrameDropped();
            }
        }

        signal.Set();
        return true;
    }

    private void DecodeLoop()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        bool attached = false;
        try
        {
            AndroidJNI.AttachCurrentThread();
            attached = true;
#else
        try
        {
#endif
            while (running)
            {
                while (pendingFrames.TryDequeue(out var nalData))
                {
                    try
                    {
                        context.Profiler.RecordFrameDequeued();
                        long stamp = context.Profiler.Stamp();
                        bool ok = DecodeFrame(nalData, out byte[] rgba, out int w, out int h);
                        context.Profiler.RecordImageDecode(stamp);

                        if (ok && rgba != null)
                        {
                            var decoded = new DecodedImage(rgba, w, h, nalData.Length);
                            context.EnqueueMainThread(() => context.ApplyDecodedImage(decoded));
                        }
                        else
                        {
                            context.Profiler.RecordDecodeFailure();
                        }
                    }
                    finally
                    {
                        Interlocked.Decrement(ref pendingCount);
                    }
                }
                signal.WaitOne(10);
            }
        }
        finally
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            ShutdownCodec();
            if (attached)
                AndroidJNI.DetachCurrentThread();
#endif
        }
    }

    private bool DecodeFrame(byte[] nalData, out byte[] rgba, out int width, out int height)
    {
        rgba = null;
        width = 0;
        height = 0;

#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            lock (codecLock)
            {
                if (!codecReady)
                {
                    // Use 0x0 — MediaCodec will determine actual size from SPS in the bitstream.
                    if (!InitCodec(0, 0))
                        return false;
                }

                // Get an input buffer.
                int inputIndex = mediaCodec.Call<int>("dequeueInputBuffer", (long)10000);
                if (inputIndex < 0)
                    return false;

                // Get the ByteBuffer for this input slot.
                AndroidJavaObject inputBuf = mediaCodec.Call<AndroidJavaObject>("getInputBuffer", inputIndex);
                if (inputBuf == null)
                    return false;

                // Clear and fill the buffer.
                inputBuf.Call<AndroidJavaObject>("clear");

                // Write nalData into the ByteBuffer using put(byte[]).
                using (var jniBytes = new AndroidJavaObject("java.lang.Object"))
                {
                    // Direct JNI approach: convert C# byte[] to Java byte[] and put into ByteBuffer.
                    IntPtr javaByteArray = AndroidJNIHelper.ConvertToJNIArray(ConvertToSBytes(nalData));

                    IntPtr putMethodId = AndroidJNIHelper.GetMethodID(
                        inputBuf.GetRawClass(), "put", "([B)Ljava/nio/ByteBuffer;");
                    jvalue[] args = new jvalue[1];
                    args[0].l = javaByteArray;
                    AndroidJNI.CallObjectMethod(inputBuf.GetRawObject(), putMethodId, args);
                    AndroidJNI.DeleteLocalRef(javaByteArray);
                }

                inputBuf.Dispose();

                // Queue the input buffer.
                mediaCodec.Call("queueInputBuffer", inputIndex, 0, nalData.Length, (long)0, 0);

                // Dequeue output.
                using (var bufferInfo = new AndroidJavaObject("android.media.MediaCodec$BufferInfo"))
                {
                    int outputIndex = mediaCodec.Call<int>("dequeueOutputBuffer", bufferInfo, (long)30000);

                    if (outputIndex == -2) // INFO_OUTPUT_FORMAT_CHANGED
                    {
                        using (var fmt = mediaCodec.Call<AndroidJavaObject>("getOutputFormat"))
                        {
                            lastWidth = fmt.Call<int>("getInteger", "width");
                            lastHeight = fmt.Call<int>("getInteger", "height");
                            MyLogs.Log($"H264Decode: Output format changed to {lastWidth}x{lastHeight}");
                        }
                        // Try again to get the actual frame.
                        outputIndex = mediaCodec.Call<int>("dequeueOutputBuffer", bufferInfo, (long)10000);
                    }

                    if (outputIndex < 0)
                        return false;

                    try
                    {
                        // Get output dimensions.
                        if (lastWidth == 0 || lastHeight == 0)
                        {
                            using (var fmt = mediaCodec.Call<AndroidJavaObject>("getOutputFormat"))
                            {
                                lastWidth = fmt.Call<int>("getInteger", "width");
                                lastHeight = fmt.Call<int>("getInteger", "height");
                            }
                        }

                        width = lastWidth;
                        height = lastHeight;

                        if (width <= 0 || height <= 0)
                            return false;

                        int offset = bufferInfo.Get<int>("offset");
                        int size = bufferInfo.Get<int>("size");

                        // Get the output ByteBuffer.
                        AndroidJavaObject outputBuf = mediaCodec.Call<AndroidJavaObject>("getOutputBuffer", outputIndex);
                        if (outputBuf == null)
                            return false;

                        // Read YUV bytes from the ByteBuffer.
                        outputBuf.Call<AndroidJavaObject>("position", offset);
                        byte[] yuvData = new byte[size];

                        IntPtr javaOutArray = AndroidJNIHelper.ConvertToJNIArray(new sbyte[size]);
                        IntPtr getMethodId = AndroidJNIHelper.GetMethodID(
                            outputBuf.GetRawClass(), "get", "([B)Ljava/nio/ByteBuffer;");
                        jvalue[] getArgs = new jvalue[1];
                        getArgs[0].l = javaOutArray;
                        AndroidJNI.CallObjectMethod(outputBuf.GetRawObject(), getMethodId, getArgs);

                        byte[] signedBytes = AndroidJNI.FromByteArray(javaOutArray);
                        AndroidJNI.DeleteLocalRef(javaOutArray);
                        outputBuf.Dispose();

                        Buffer.BlockCopy(signedBytes, 0, yuvData, 0, Math.Min(signedBytes.Length, yuvData.Length));

                        rgba = ConvertNV12ToRGBA(yuvData, width, height);
                        return rgba != null;
                    }
                    finally
                    {
                        mediaCodec.Call("releaseOutputBuffer", outputIndex, false);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            MyLogs.Log($"[WARN] H264Decode: {ex.Message}");
            return false;
        }
#else
        return false;
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private bool InitCodec(int w, int h)
    {
        try
        {
            ShutdownCodec();

            // If dimensions are 0, use a placeholder — MediaCodec will adapt from SPS.
            int initW = w > 0 ? w : 1920;
            int initH = h > 0 ? h : 1080;

            AndroidJavaObject format;
            using (var mediaFormatClass = new AndroidJavaClass("android.media.MediaFormat"))
            {
                format = mediaFormatClass.CallStatic<AndroidJavaObject>(
                    "createVideoFormat", "video/avc", initW, initH);
            }

            // COLOR_FormatYUV420SemiPlanar = 21
            format.Call("setInteger", "color-format", 21);

            using (var codecClass = new AndroidJavaClass("android.media.MediaCodec"))
            {
                mediaCodec = codecClass.CallStatic<AndroidJavaObject>("createDecoderByType", "video/avc");
            }

            mediaCodec.Call("configure", format, (AndroidJavaObject)null, (AndroidJavaObject)null, 0);
            mediaCodec.Call("start");

            format.Dispose();
            codecReady = true;
            lastWidth = 0;
            lastHeight = 0;
            MyLogs.Log($"H264Decode: MediaCodec initialized (initial {initW}x{initH})");
            return true;
        }
        catch (Exception ex)
        {
            MyLogs.Log($"[ERROR] H264Decode: Failed to init MediaCodec - {ex.Message}");
            ShutdownCodec();
            return false;
        }
    }

    private void ShutdownCodec()
    {
        try
        {
            if (mediaCodec != null)
            {
                mediaCodec.Call("stop");
                mediaCodec.Call("release");
                mediaCodec.Dispose();
                mediaCodec = null;
            }
            codecReady = false;
            lastWidth = 0;
            lastHeight = 0;
        }
        catch (Exception) { }
    }

    private static sbyte[] ConvertToSBytes(byte[] data)
    {
        var result = new sbyte[data.Length];
        for (int i = 0; i < data.Length; i++)
            result[i] = unchecked((sbyte)data[i]);
        return result;
    }

    private static byte[] ConvertNV12ToRGBA(byte[] nv12, int width, int height)
    {
        int frameSize = width * height;
        if (nv12.Length < frameSize * 3 / 2)
            return null;

        byte[] rgba = new byte[frameSize * 4];

        for (int y = 0; y < height; y++)
        {
            int yRowStart = y * width;
            // Flip vertically for Unity.
            int dstRow = (height - 1 - y) * width;
            int uvRowStart = frameSize + (y / 2) * width;

            for (int x = 0; x < width; x++)
            {
                int yVal = nv12[yRowStart + x] & 0xFF;
                int uvIndex = uvRowStart + (x & ~1);
                int uVal = (nv12[uvIndex] & 0xFF) - 128;
                int vVal = (nv12[uvIndex + 1] & 0xFF) - 128;

                int r = yVal + (int)(1.402f * vVal);
                int g = yVal - (int)(0.344f * uVal) - (int)(0.714f * vVal);
                int b = yVal + (int)(1.772f * uVal);

                int dst = (dstRow + x) * 4;
                rgba[dst] = (byte)Mathf.Clamp(r, 0, 255);
                rgba[dst + 1] = (byte)Mathf.Clamp(g, 0, 255);
                rgba[dst + 2] = (byte)Mathf.Clamp(b, 0, 255);
                rgba[dst + 3] = 255;
            }
        }

        return rgba;
    }
#endif

    public void Dispose()
    {
        running = false;
        signal.Set();
        try { decodeThread?.Join(500); } catch { }
        decodeThread = null;
        signal.Dispose();
        while (pendingFrames.TryDequeue(out _)) { }
    }
}
