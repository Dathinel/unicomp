// SPDX-License-Identifier: GPL-3.0-only
// Copyright (C) 2026 Dathinel
//
// This file is part of Unicomp, licensed under the GNU General Public
// License version 3 only, with an additional permission under section 7
// for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

using System.Runtime.Versioning;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.Windows.Windows;

namespace Unicomp.App.Services.Animation;

/// <summary>H.264/HEVC en MP4 con el Sink Writer de Windows y sus transformaciones de hardware habilitadas.</summary>
[SupportedOSPlatform("windows10.0")]
internal sealed unsafe partial class AnimationMp4Writer : IDisposable
{
    private IMFSinkWriter* _writer;
    private uint _stream;
    private readonly int _width;
    private readonly int _height;
    private readonly long _num;
    private readonly long _den;
    private long _frame;
    private bool _started;
    private bool _com;
    private bool _completed;

    public AnimationMp4Writer(string path, int width, int height, long num, long den, bool hevc = false, int bitrate = 50_000_000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (width is < 2 or > 8192 || width % 2 != 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (height is < 2 or > 8192 || height % 2 != 0) throw new ArgumentOutOfRangeException(nameof(height));
        if (num is < 1 or > uint.MaxValue || den is < 1 or > uint.MaxValue) throw new ArgumentOutOfRangeException(nameof(num));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bitrate);
        (_width, _height, _num, _den) = (width, height, num, den);
        IMFAttributes* attributes = null;
        IMFMediaType* output = null;
        IMFMediaType* input = null;
        try
        {
            HRESULT hr = CoInitializeEx(null, 0);
            _com = hr.SUCCEEDED;
            if (hr.FAILED && hr.Value != unchecked((int)0x80010106)) Check(hr);
            Check(MFStartup(0x20070, 0));
            _started = true;
            Check(MFCreateAttributes(&attributes, 3));
            SetUInt(attributes, MF.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
            SetUInt(attributes, MF.MF_SINK_WRITER_DISABLE_THROTTLING, 1);
            SetGuid(attributes, MF.MF_TRANSCODE_CONTAINERTYPE, MFTranscodeContainerType.MFTranscodeContainerType_MPEG4);
            IMFSinkWriter* writer;
            fixed (char* url = path) Check(MFCreateSinkWriterFromURL(url, null, attributes, &writer));
            _writer = writer;
            Check(MFCreateMediaType(&output));
            Configure(output, hevc ? MFVideoFormat.MFVideoFormat_HEVC : MFVideoFormat.MFVideoFormat_H264);
            SetUInt((IMFAttributes*)output, MF.MF_MT_AVG_BITRATE, (uint)bitrate);
            if (!hevc) SetUInt((IMFAttributes*)output, MF.MF_MT_MPEG2_PROFILE, 100);
            uint stream;
            Check(_writer->AddStream(output, &stream));
            _stream = stream;
            Check(MFCreateMediaType(&input));
            Configure(input, MFVideoFormat.MFVideoFormat_NV12);
            Check(_writer->SetInputMediaType(_stream, input, null));
            Check(_writer->BeginWriting());
        }
        catch { Dispose(); throw; }
        finally
        {
            if (input != null) input->Release();
            if (output != null) output->Release();
            if (attributes != null) attributes->Release();
        }
    }

    private void Configure(IMFMediaType* type, Guid subtype)
    {
        var a = (IMFAttributes*)type;
        SetGuid(a, MF.MF_MT_MAJOR_TYPE, new Guid("73646976-0000-0010-8000-00aa00389b71"));
        SetGuid(a, MF.MF_MT_SUBTYPE, subtype);
        SetUInt(a, MF.MF_MT_INTERLACE_MODE, 2);
        SetLong(a, MF.MF_MT_FRAME_SIZE, ((ulong)_width << 32) | (uint)_height);
        SetLong(a, MF.MF_MT_FRAME_RATE, ((ulong)_num << 32) | (uint)_den);
        SetLong(a, MF.MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
    }

    public void WriteFrame(byte[] bgra)
    {
        ObjectDisposedException.ThrowIf(_writer == null || _completed, this);
        ArgumentNullException.ThrowIfNull(bgra);
        if (bgra.Length != checked(_width * _height * 4)) throw new ArgumentException("El cuadro no tiene el tamaño del vídeo.", nameof(bgra));
        IMFMediaBuffer* buffer = null;
        IMFSample* sample = null;
        try
        {
            uint size = (uint)(_width * _height * 3 / 2);
            Check(MFCreateMemoryBuffer(size, &buffer));
            byte* destination;
            Check(buffer->Lock(&destination, null, null));
            try { ConvertNv12(bgra, new Span<byte>(destination, (int)size)); }
            finally { Check(buffer->Unlock()); }
            Check(buffer->SetCurrentLength(size));
            Check(MFCreateSample(&sample));
            Check(sample->AddBuffer(buffer));
            long time = Timestamp(_frame);
            Check(sample->SetSampleTime(time));
            Check(sample->SetSampleDuration(Timestamp(_frame + 1) - time));
            Check(_writer->WriteSample(_stream, sample));
            _frame++;
        }
        finally
        {
            if (sample != null) sample->Release();
            if (buffer != null) buffer->Release();
        }
    }

    private long Timestamp(long frame) => checked((long)((Int128)frame * 10_000_000 * _den / _num));

    private void ConvertNv12(byte[] bgra, Span<byte> output)
    {
        int uv = _width * _height;
        for (int y = 0; y < _height; y++)
            for (int x = 0; x < _width; x++)
            {
                int p = (y * _width + x) * 4;
                int b = bgra[p], g = bgra[p + 1], r = bgra[p + 2];
                output[y * _width + x] = (byte)Math.Clamp(((66 * r + 129 * g + 25 * b + 128) >> 8) + 16, 16, 235);
                if ((x & 1) != 0 || (y & 1) != 0) continue;
                int sr = 0, sg = 0, sb = 0;
                for (int dy = 0; dy < 2; dy++)
                    for (int dx = 0; dx < 2; dx++)
                    {
                        int q = ((y + dy) * _width + x + dx) * 4;
                        sb += bgra[q]; sg += bgra[q + 1]; sr += bgra[q + 2];
                    }
                int u = ((-38 * sr - 74 * sg + 112 * sb + 512) >> 10) + 128;
                int v = ((112 * sr - 94 * sg - 18 * sb + 512) >> 10) + 128;
                int at = uv + y / 2 * _width + x;
                output[at] = (byte)Math.Clamp(u, 16, 240);
                output[at + 1] = (byte)Math.Clamp(v, 16, 240);
            }
    }

    public void Complete()
    {
        ObjectDisposedException.ThrowIf(_writer == null, this);
        if (_completed) return;
        Check(_writer->Finalize());
        _completed = true;
    }

    public void Dispose()
    {
        if (_writer != null) { _writer->Release(); _writer = null; }
        if (_started) { MFShutdown(); _started = false; }
        if (_com) { CoUninitialize(); _com = false; }
    }

    private static void SetGuid(IMFAttributes* a, Guid key, Guid value) => Check(a->SetGUID(&key, &value));
    private static void SetUInt(IMFAttributes* a, Guid key, uint value) => Check(a->SetUINT32(&key, value));
    private static void SetLong(IMFAttributes* a, Guid key, ulong value) => Check(a->SetUINT64(&key, value));
    private static void Check(HRESULT hr)
    {
        if (hr.FAILED) throw new InvalidOperationException($"Media Foundation no pudo codificar el vídeo (0x{hr.Value:X8}). Puedes exportar PNG; comprueba los códecs de Windows o el Media Feature Pack.");
    }
}
