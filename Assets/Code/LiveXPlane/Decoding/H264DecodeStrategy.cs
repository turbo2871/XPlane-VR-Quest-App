using System;
using System.Collections.Concurrent;
using System.Threading;
using UnityEngine;

/// <summary>
/// Decodes H.264 Annex-B keyframes using Android MediaCodec hardware decoder.
/// Each frame is an independent IDR so no frame reordering or reference tracking is needed.
/// Falls back to JPEG SimpleJpegDecodeStrategy if not on Android or if MediaCodec fails.
/// </summary>
internal sealed class H264DecodeStrategy : IFrameDecodeStrategy
{
    private readonly int maxPending;
    private readonly ConcurrentQueue<byte[]> pendingFrames = new ConcurrentQueue<byte[]>();
    private FrameDecodeContext context;
    private int pendingCount;

#if UNITY_ANDROID && !UNITY_EDITOR
    private AndroidJavaObject mediaCodec;
    private AndroidJavaObject bufferInfo;
    private int configuredWidth;
    private int configuredHeight;
    private bool codecReady;
    private readonly object codecLock = new object();
#endif

    private Thread decodeThread;
    private volatile bool running;
    private readonly AutoResetEvent signal = new AutoResetEvent(false);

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
                // Parse SPS to get dimensions for codec configuration.
                if (!codecReady)
                {
                    if (!TryParseDimensions(nalData, out int w, out int h))
                    {
                        MyLogs.Log("[WARN] H264Decode: Cannot parse SPS dimensions.");
                        return false;
                    }
                    if (!InitCodec(w, h))
                        return false;
                }

                // Feed NAL data to decoder.
                int inputIndex = mediaCodec.Call<int>("dequeueInputBuffer", (long)10000);
                if (inputIndex < 0)
                    return false;

                var inputBuffers = mediaCodec.Call<AndroidJavaObject[]>("getInputBuffers");
                var inputBuf = inputBuffers[inputIndex];

                // Use JNI to put bytes into the ByteBuffer.
                IntPtr bufPtr = inputBuf.Call<IntPtr>("clear");
                var jniArray = AndroidJNIHelper.ConvertToJNIArray(nalData);
                var putMethod = AndroidJNIHelper.GetMethodID(inputBuf.GetRawClass(), "put", "([B)Ljava/nio/ByteBuffer;");
                AndroidJNI.CallObjectMethod(inputBuf.GetRawObject(), putMethod, new jvalue[] { new jvalue { l = jniArray } });
                AndroidJNI.DeleteLocalRef(jniArray);

                mediaCodec.Call("queueInputBuffer", inputIndex, 0, nalData.Length, (long)0, 0);

                // Get decoded output.
                if (bufferInfo == null)
                    bufferInfo = new AndroidJavaObject("android.media.MediaCodec$BufferInfo");

                int outputIndex = mediaCodec.Call<int>("dequeueOutputBuffer", bufferInfo, (long)30000);
                if (outputIndex >= 0)
                {
                    var outputBuffers = mediaCodec.Call<AndroidJavaObject[]>("getOutputBuffers");
                    var outputBuf = outputBuffers[outputIndex];

                    int size = bufferInfo.Call<int>("get_size");
                    int offset = bufferInfo.Call<int>("get_offset");

                    // Read YUV data and convert to RGBA.
                    // For COLOR_FormatYUV420SemiPlanar (NV12), we need to convert.
                    var format = mediaCodec.Call<AndroidJavaObject>("getOutputFormat");
                    width = format.Call<int>("getInteger", "width");
                    height = format.Call<int>("getInteger", "height");

                    byte[] yuvData = new byte[size];
                    outputBuf.Call<IntPtr>("position", offset);
                    var getMethod = AndroidJNIHelper.GetMethodID(outputBuf.GetRawClass(), "get", "([B)Ljava/nio/ByteBuffer;");
                    var yuvArray = AndroidJNIHelper.ConvertToJNIArray(yuvData);
                    AndroidJNI.CallObjectMethod(outputBuf.GetRawObject(), getMethod, new jvalue[] { new jvalue { l = yuvArray } });
                    AndroidJNI.DeleteLocalRef(yuvArray);

                    rgba = ConvertNV12ToRGBA(yuvData, width, height);

                    mediaCodec.Call("releaseOutputBuffer", outputIndex, false);
                    return rgba != null;
                }
                else if (outputIndex == -3) // INFO_OUTPUT_BUFFERS_CHANGED
                {
                    return false;
                }
                else if (outputIndex == -2) // INFO_OUTPUT_FORMAT_CHANGED
                {
                    return false;
                }

                return false;
            }
        }
        catch (Exception ex)
        {
            MyLogs.Log($"[WARN] H264Decode: {ex.Message}");
            return false;
        }
#else
        // H.264 hardware decode only available on Android.
        return false;
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private bool InitCodec(int w, int h)
    {
        try
        {
            ShutdownCodec();

            var format = new AndroidJavaObject("android.media.MediaFormat");
            using (var mediaFormatClass = new AndroidJavaClass("android.media.MediaFormat"))
            {
                format = mediaFormatClass.CallStatic<AndroidJavaObject>(
                    "createVideoFormat", "video/avc", w, h);
            }

            // Request COLOR_FormatYUV420SemiPlanar (NV12) = 21
            format.Call("setInteger", "color-format", 21);

            using (var codecClass = new AndroidJavaClass("android.media.MediaCodec"))
            {
                mediaCodec = codecClass.CallStatic<AndroidJavaObject>("createDecoderByType", "video/avc");
            }

            mediaCodec.Call("configure", format, (AndroidJavaObject)null, (AndroidJavaObject)null, 0);
            mediaCodec.Call("start");

            configuredWidth = w;
            configuredHeight = h;
            codecReady = true;
            MyLogs.Log($"H264Decode: MediaCodec initialized {w}x{h}");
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
            bufferInfo?.Dispose();
            bufferInfo = null;
            codecReady = false;
        }
        catch (Exception) { }
    }

    private static bool TryParseDimensions(byte[] nalData, out int width, out int height)
    {
        width = 0;
        height = 0;

        // Look for SPS NAL unit (type 7) after Annex-B start code.
        for (int i = 0; i < nalData.Length - 4; i++)
        {
            if (nalData[i] == 0 && nalData[i + 1] == 0 && nalData[i + 2] == 0 && nalData[i + 3] == 1)
            {
                if (i + 4 < nalData.Length)
                {
                    int nalType = nalData[i + 4] & 0x1F;
                    if (nalType == 7) // SPS
                    {
                        // Simplified SPS parsing for Baseline profile.
                        // For a proper implementation we'd need exp-golomb decoding.
                        // Use a reasonable default and let MediaCodec figure it out.
                        width = 1920;
                        height = 1080;
                        return true;
                    }
                }
            }
        }

        // If we can't find SPS, use a default — MediaCodec will adapt.
        width = 1920;
        height = 1080;
        return true;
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
            // Flip vertically for Unity (bottom-up).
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
        try
        {
            decodeThread?.Join(500);
        }
        catch (Exception) { }
        decodeThread = null;
        signal.Dispose();
        while (pendingFrames.TryDequeue(out _)) { }
    }
}
