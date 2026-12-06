#include "AudioCapture.h"
#include "Clock.h"
#include <mmreg.h>
#include <ks.h>
#include <ksmedia.h>
#include <algorithm>
#include <cstdio>

bool AudioCapture::Start(Callback onSamples)
{
    if (m_running) return true;
    m_callback = onSamples;
    m_state = 0;
    m_running = true;

    // WASAPI objects are created on the capture thread itself, then we wait for it to report back
    m_thread = std::thread(&AudioCapture::Loop, this);
    for (int i = 0; i < 300 && m_state == 0; i++) Sleep(10);

    if (m_state != 1) { Stop(); return false; }
    return true;
}

void AudioCapture::Stop()
{
    m_running = false;
    if (m_thread.joinable()) m_thread.join();
}

// Sends silence from m_nextTime up to 'upTo', in chunks of at most 10 ms
void AudioCapture::EmitSilence(LONGLONG upTo)
{
    while (m_nextTime < upTo)
    {
        LONGLONG frames = (upTo - m_nextTime) * m_rate / 10'000'000;
        frames = (std::min)(frames, (LONGLONG)(m_rate / 100));
        if (frames <= 0) break;

        m_silence.assign((size_t)frames * m_channels, 0.0f);
        if (m_callback) m_callback(m_silence.data(), (UINT32)frames, m_nextTime);
        m_nextTime += frames * 10'000'000 / m_rate;
    }
}

void AudioCapture::Loop()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    ComPtr<IMMDeviceEnumerator> enumerator;
    ComPtr<IMMDevice>           device;
    ComPtr<IAudioClient>        client;
    ComPtr<IAudioCaptureClient> capture;
    WAVEFORMATEX* format = nullptr;

    // 1. The default output device (speakers/headphones)
    HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&enumerator));
    if (SUCCEEDED(hr)) hr = enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device);
    if (SUCCEEDED(hr)) hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void**)client.GetAddressOf());

    // 2. Its native format (shared mode is almost always 32-bit float)
    if (SUCCEEDED(hr)) hr = client->GetMixFormat(&format);

    bool isFloat = false;
    if (SUCCEEDED(hr))
    {
        isFloat = format->wFormatTag == WAVE_FORMAT_IEEE_FLOAT ||
            (format->wFormatTag == WAVE_FORMAT_EXTENSIBLE &&
                reinterpret_cast<WAVEFORMATEXTENSIBLE*>(format)->SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
    }

    // 3. Open it in LOOPBACK mode = capture what's being played
    if (SUCCEEDED(hr)) hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK,
        1'000'000 /* 100 ms buffer */, 0, format, nullptr);
    if (SUCCEEDED(hr)) hr = client->GetService(IID_PPV_ARGS(&capture));
    if (SUCCEEDED(hr)) hr = client->Start();

    if (FAILED(hr) || !isFloat)
    {
        printf("[audio] init failed 0x%08X (float format: %s)\n", hr, isFloat ? "yes" : "no");
        if (format) CoTaskMemFree(format);
        m_state = -1;
        CoUninitialize();
        return;
    }

    m_rate = format->nSamplesPerSec;
    m_channels = format->nChannels;
    m_nextTime = Qpc100ns();   // the stream starts now (with silence if nothing is playing)
    printf("[audio] loopback ready: %d Hz, %d channels\n", m_rate, m_channels);
    m_state = 1;

    std::vector<float> zeros;

    // 4. Every 10 ms, collect whatever audio has arrived
    while (m_running)
    {
        Sleep(10);

        UINT32 packetFrames = 0;
        while (SUCCEEDED(capture->GetNextPacketSize(&packetFrames)) && packetFrames > 0)
        {
            BYTE* data = nullptr;
            UINT32 frames = 0;
            DWORD  flags = 0;
            UINT64 devicePos = 0, qpcPos = 0;
            if (FAILED(capture->GetBuffer(&data, &frames, &flags, &devicePos, &qpcPos))) break;

            LONGLONG time = (LONGLONG)qpcPos;

            // A gap bigger than 20 ms before this packet? Fill it with silence first
            if (time > m_nextTime + 200'000) EmitSilence(time);

            const float* samples = reinterpret_cast<const float*>(data);
            if (flags & AUDCLNT_BUFFERFLAGS_SILENT)
            {
                zeros.assign((size_t)frames * m_channels, 0.0f);
                samples = zeros.data();
            }

            if (m_callback) m_callback(samples, frames, time);
            m_nextTime = (std::max)(m_nextTime, time) + (LONGLONG)frames * 10'000'000 / m_rate;

            capture->ReleaseBuffer(frames);
        }

        // Nothing playing for a while? Keep the stream going with silence,
        // staying 20 ms behind "now" so real audio arriving late still fits after it
        LONGLONG now = Qpc100ns();
        if (now - m_nextTime > 500'000) EmitSilence(now - 200'000);
    }

    client->Stop();
    CoTaskMemFree(format);
    CoUninitialize();
    printf("[audio] stopped\n");
}