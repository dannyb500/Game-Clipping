#pragma once
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mftransform.h>
#include <wrl/client.h>
#include <vector>
#include <cstdint>

using Microsoft::WRL::ComPtr;

// One compressed chunk of AAC audio (1024 samples per channel)
struct AudioPacket
{
    std::vector<uint8_t> data;
    LONGLONG time = 0;      // 100ns units
    LONGLONG duration = 0;
};

// Encodes float PCM audio to AAC using Windows' built-in encoder
class AudioEncoder
{
public:
    // bitrate must be one of: 96000, 128000, 160000, 192000
    bool Init(int sampleRate, int channels, int bitrate);
    void Encode(const float* samples, UINT32 frames, LONGLONG time, std::vector<AudioPacket>& out);
    void Shutdown();
    ~AudioEncoder() { Shutdown(); }

    // The exact AAC format, needed later when writing the MP4
    IMFMediaType* OutputType() const { return m_outType.Get(); }

private:
    ComPtr<IMFTransform> m_mft;
    ComPtr<IMFMediaType> m_outType;
    std::vector<int16_t> m_pcm;
    int   m_rate = 0, m_channels = 0;
    DWORD m_outSize = 0;
    bool  m_started = false;
};