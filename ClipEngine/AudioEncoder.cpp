#include "AudioEncoder.h"
#include <mferror.h>
#include <algorithm>
#include <cstdio>

#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "mfuuid.lib")

bool AudioEncoder::Init(int sampleRate, int channels, int bitrate)
{
    m_rate = sampleRate;
    m_channels = channels;

    HRESULT hr = MFStartup(MF_VERSION);
    if (FAILED(hr)) return false;
    m_started = true;

    // 1. Find Windows' AAC encoder (PCM in, AAC out)
    MFT_REGISTER_TYPE_INFO inInfo = { MFMediaType_Audio, MFAudioFormat_PCM };
    MFT_REGISTER_TYPE_INFO outInfo = { MFMediaType_Audio, MFAudioFormat_AAC };
    IMFActivate** activates = nullptr;
    UINT32 count = 0;
    hr = MFTEnumEx(MFT_CATEGORY_AUDIO_ENCODER, MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG_SORTANDFILTER,
        &inInfo, &outInfo, &activates, &count);
    if (FAILED(hr) || count == 0) { printf("[aac] no AAC encoder found\n"); return false; }

    hr = activates[0]->ActivateObject(IID_PPV_ARGS(&m_mft));
    for (UINT32 i = 0; i < count; i++) activates[i]->Release();
    CoTaskMemFree(activates);
    if (FAILED(hr)) { printf("[aac] ActivateObject failed 0x%08X\n", hr); return false; }

    // 2. Input: 16-bit PCM
    ComPtr<IMFMediaType> inType;
    MFCreateMediaType(&inType);
    inType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
    inType->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
    inType->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
    inType->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, sampleRate);
    inType->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, channels);
    inType->SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, channels * 2);
    inType->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, sampleRate * channels * 2);

    // 3. Output: AAC-LC, raw packets (what MP4 files store)
    ComPtr<IMFMediaType> outType;
    MFCreateMediaType(&outType);
    outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
    outType->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_AAC);
    outType->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
    outType->SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, sampleRate);
    outType->SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, channels);
    outType->SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, bitrate / 8);
    outType->SetUINT32(MF_MT_AAC_PAYLOAD_TYPE, 0);                       // raw
    outType->SetUINT32(MF_MT_AAC_AUDIO_PROFILE_LEVEL_INDICATION, 0x29);  // AAC-LC

    // Encoders differ on which type must be set first, so try both orders
    hr = m_mft->SetOutputType(0, outType.Get(), 0);
    if (SUCCEEDED(hr)) hr = m_mft->SetInputType(0, inType.Get(), 0);
    if (FAILED(hr))
    {
        hr = m_mft->SetInputType(0, inType.Get(), 0);
        if (SUCCEEDED(hr)) hr = m_mft->SetOutputType(0, outType.Get(), 0);
    }
    if (FAILED(hr)) { printf("[aac] set types failed 0x%08X\n", hr); return false; }

    // Keep the encoder's final output type (it includes extra decoder info the MP4 needs)
    m_mft->GetOutputCurrentType(0, &m_outType);

    MFT_OUTPUT_STREAM_INFO info = {};
    m_mft->GetOutputStreamInfo(0, &info);
    m_outSize = info.cbSize ? info.cbSize : 8192;

    m_mft->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING, 0);
    m_mft->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM, 0);

    printf("[aac] ready: %d Hz, %d ch, %d kbps\n", sampleRate, channels, bitrate / 1000);
    return true;
}

void AudioEncoder::Encode(const float* samples, UINT32 frames, LONGLONG time, std::vector<AudioPacket>& out)
{
    if (!m_mft || frames == 0) return;

    // 1. Float (-1..1) -> 16-bit integer
    size_t count = (size_t)frames * m_channels;
    m_pcm.resize(count);
    for (size_t i = 0; i < count; i++)
    {
        float s = (std::max)(-1.0f, (std::min)(1.0f, samples[i]));
        m_pcm[i] = (int16_t)(s * 32767.0f);
    }

    // 2. Wrap it in a Media Foundation sample
    DWORD bytes = (DWORD)(count * sizeof(int16_t));
    ComPtr<IMFMediaBuffer> buf;
    if (FAILED(MFCreateMemoryBuffer(bytes, &buf))) return;
    BYTE* dst = nullptr;
    buf->Lock(&dst, nullptr, nullptr);
    memcpy(dst, m_pcm.data(), bytes);
    buf->Unlock();
    buf->SetCurrentLength(bytes);

    ComPtr<IMFSample> in;
    MFCreateSample(&in);
    in->AddBuffer(buf.Get());
    in->SetSampleTime(time);
    in->SetSampleDuration((LONGLONG)frames * 10'000'000LL / m_rate);

    HRESULT hr = m_mft->ProcessInput(0, in.Get(), 0);
    if (FAILED(hr)) { printf("[aac] ProcessInput failed 0x%08X\n", hr); return; }

    // 3. Collect every finished AAC packet
    while (true)
    {
        ComPtr<IMFSample> outSample;
        ComPtr<IMFMediaBuffer> outBuf;
        MFCreateSample(&outSample);
        MFCreateMemoryBuffer(m_outSize, &outBuf);
        outSample->AddBuffer(outBuf.Get());

        MFT_OUTPUT_DATA_BUFFER ob = {};
        ob.pSample = outSample.Get();
        DWORD status = 0;
        hr = m_mft->ProcessOutput(0, 1, &ob, &status);
        if (ob.pEvents) ob.pEvents->Release();

        if (hr == MF_E_TRANSFORM_NEED_MORE_INPUT) break;   // all done for now
        if (FAILED(hr)) { printf("[aac] ProcessOutput failed 0x%08X\n", hr); break; }

        AudioPacket p;
        outSample->GetSampleTime(&p.time);
        outSample->GetSampleDuration(&p.duration);

        BYTE* data = nullptr;
        DWORD len = 0;
        if (SUCCEEDED(outBuf->Lock(&data, nullptr, &len)))
        {
            p.data.assign(data, data + len);
            outBuf->Unlock();
        }
        if (!p.data.empty()) out.push_back(std::move(p));
    }
}

void AudioEncoder::Shutdown()
{
    if (m_mft)
    {
        m_mft->ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
        m_mft.Reset();
    }
    m_outType.Reset();
    if (m_started) { MFShutdown(); m_started = false; }
}