#include "Muxer.h"
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <cstring>
#include <cstdio>

#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "mfreadwrite.lib")
#pragma comment(lib, "mfuuid.lib")

// Finds the next 00 00 01 or 00 00 00 01 start code at or after 'from'
static size_t FindStartCode(const std::vector<uint8_t>& d, size_t from)
{
    for (size_t k = from; k + 3 <= d.size(); k++)
    {
        if (d[k] == 0 && d[k + 1] == 0 &&
            (d[k + 2] == 1 || (k + 3 < d.size() && d[k + 2] == 0 && d[k + 3] == 1)))
            return k;
    }
    return d.size();
}

// Pulls the SPS (type 7) and PPS (type 8) NAL units out of a keyframe
static std::vector<uint8_t> ExtractSpsPps(const std::vector<uint8_t>& d)
{
    std::vector<uint8_t> out;
    size_t s = FindStartCode(d, 0);
    while (s < d.size())
    {
        size_t hdr = (d[s + 2] == 1) ? 3 : 4;
        if (s + hdr >= d.size()) break;
        size_t next = FindStartCode(d, s + hdr);
        uint8_t type = d[s + hdr] & 0x1F;
        if (type == 7 || type == 8)
        {
            const uint8_t sc[] = { 0, 0, 0, 1 };
            out.insert(out.end(), sc, sc + 4);
            out.insert(out.end(), d.begin() + s + hdr, d.begin() + next);
        }
        s = next;
    }
    return out;
}

// Wraps bytes in a Media Foundation sample
static HRESULT MakeSample(const std::vector<uint8_t>& bytes, LONGLONG time, LONGLONG duration,
    bool keyframe, ComPtr<IMFSample>& out)
{
    ComPtr<IMFMediaBuffer> buf;
    HRESULT hr = MFCreateMemoryBuffer((DWORD)bytes.size(), &buf);
    if (FAILED(hr)) return hr;
    BYTE* dst = nullptr;
    buf->Lock(&dst, nullptr, nullptr);
    memcpy(dst, bytes.data(), bytes.size());
    buf->Unlock();
    buf->SetCurrentLength((DWORD)bytes.size());

    hr = MFCreateSample(&out);
    if (FAILED(hr)) return hr;
    out->AddBuffer(buf.Get());
    out->SetSampleTime(time);
    out->SetSampleDuration(duration);
    if (keyframe) out->SetUINT32(MFSampleExtension_CleanPoint, TRUE);
    return S_OK;
}

HRESULT WriteMp4(const wchar_t* path,
    const std::vector<EncodedPacket>& video, size_t startIndex,
    const std::vector<AudioPacket>& audio, IMFMediaType* audioType,
    int width, int height, int fps, int bitrate)
{
    if (startIndex >= video.size()) return E_INVALIDARG;

    std::vector<uint8_t> seqHeader = ExtractSpsPps(video[startIndex].data);
    if (seqHeader.empty()) { printf("[save] no SPS/PPS found in keyframe\n"); return E_FAIL; }

    HRESULT hr = MFStartup(MF_VERSION);
    if (FAILED(hr)) return hr;

    ComPtr<IMFSinkWriter> writer;
    hr = MFCreateSinkWriterFromURL(path, nullptr, nullptr, &writer);
    if (FAILED(hr)) { printf("[save] create writer failed 0x%08X\n", hr); MFShutdown(); return hr; }

    // --- Video stream (H.264, passthrough) ---
    ComPtr<IMFMediaType> vType;
    MFCreateMediaType(&vType);
    vType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    vType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264);
    vType->SetUINT32(MF_MT_AVG_BITRATE, bitrate);
    vType->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
    MFSetAttributeSize(vType.Get(), MF_MT_FRAME_SIZE, width, height);
    MFSetAttributeRatio(vType.Get(), MF_MT_FRAME_RATE, fps, 1);
    MFSetAttributeRatio(vType.Get(), MF_MT_PIXEL_ASPECT_RATIO, 1, 1);
    vType->SetBlob(MF_MT_MPEG_SEQUENCE_HEADER, seqHeader.data(), (UINT32)seqHeader.size());

    DWORD vStream = 0;
    hr = writer->AddStream(vType.Get(), &vStream);
    if (SUCCEEDED(hr)) hr = writer->SetInputMediaType(vStream, vType.Get(), nullptr);
    if (FAILED(hr)) { printf("[save] video stream setup failed 0x%08X\n", hr); MFShutdown(); return hr; }

    // --- Audio stream (AAC, passthrough), if we have any ---
    bool hasAudio = audioType && !audio.empty();
    DWORD aStream = 0;
    if (hasAudio)
    {
        hr = writer->AddStream(audioType, &aStream);
        if (SUCCEEDED(hr)) hr = writer->SetInputMediaType(aStream, audioType, nullptr);
        if (FAILED(hr))
        {
            printf("[save] audio stream setup failed 0x%08X, saving without audio\n", hr);
            MFShutdown();
            return WriteMp4(path, video, startIndex, {}, nullptr, width, height, fps, bitrate);
        }
    }

    hr = writer->BeginWriting();
    if (FAILED(hr)) { printf("[save] BeginWriting failed 0x%08X\n", hr); MFShutdown(); return hr; }

    // --- Write both streams in time order, shifted so the clip starts at 0 ---
    LONGLONG t0 = video[startIndex].time;
    size_t vi = startIndex, ai = 0;

    while (SUCCEEDED(hr) && (vi < video.size() || (hasAudio && ai < audio.size())))
    {
        bool takeVideo = vi < video.size() &&
            (!hasAudio || ai >= audio.size() || video[vi].time <= audio[ai].time);

        ComPtr<IMFSample> sample;
        if (takeVideo)
        {
            const auto& p = video[vi++];
            hr = MakeSample(p.data, p.time - t0, p.duration, p.keyframe, sample);
            if (SUCCEEDED(hr)) hr = writer->WriteSample(vStream, sample.Get());
        }
        else
        {
            const auto& p = audio[ai++];
            hr = MakeSample(p.data, p.time - t0, p.duration, true, sample);
            if (SUCCEEDED(hr)) hr = writer->WriteSample(aStream, sample.Get());
        }
    }

    if (SUCCEEDED(hr)) hr = writer->Finalize();   // writes the MP4 index; file is playable after this
    if (FAILED(hr)) printf("[save] writing failed 0x%08X\n", hr);

    writer.Reset();
    MFShutdown();
    return hr;
}