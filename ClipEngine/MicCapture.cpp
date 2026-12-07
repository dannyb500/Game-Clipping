#include "MicCapture.h"
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <mmreg.h>
#include <ks.h>
#include <ksmedia.h>
#include <wrl/client.h>
#include <algorithm>
#include <cstdio>

using Microsoft::WRL::ComPtr;

bool MicCapture::Start(const std::wstring& deviceId, int sampleRate, int channels)
{
    if (m_running) return true;
    m_deviceId = deviceId;
    m_rate = sampleRate;
    m_channels = channels;
    m_state = 0;
    m_running = true;
    m_thread = std::thread(&MicCapture::Loop, this);
    for (int i = 0; i < 300 && m_state == 0; i++) Sleep(10);
    if (m_state != 1) { Stop(); return false; }
    return true;
}

void MicCapture::Stop()
{
    m_running = false;
    if (m_thread.joinable()) m_thread.join();
    std::lock_guard<std::mutex> g(m_lock);
    m_queue.clear();
}

void MicCapture::MixInto(float* mix, UINT32 frames, float gain)
{
    std::lock_guard<std::mutex> g(m_lock);
    size_t n = (std::min)((size_t)frames * m_channels, m_queue.size());
    for (size_t i = 0; i < n; i++)
    {
        mix[i] += m_queue.front() * gain;
        m_queue.pop_front();
    }
}

void MicCapture::Loop()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    ComPtr<IMMDeviceEnumerator> enumerator;
    ComPtr<IMMDevice>           device;
    ComPtr<IAudioClient>        client;
    ComPtr<IAudioCaptureClient> capture;

    HRESULT hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&enumerator));
    if (SUCCEEDED(hr))
        hr = m_deviceId.empty()
            ? enumerator->GetDefaultAudioEndpoint(eCapture, eConsole, &device)
            : enumerator->GetDevice(m_deviceId.c_str(), &device);
    if (SUCCEEDED(hr)) hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void**)client.GetAddressOf());

    // Ask for exactly the game audio's format (32-bit float, same rate and channels).
    // AUTOCONVERTPCM makes Windows resample/remix whatever the mic really is (mono, 44.1 kHz, ...).
    WAVEFORMATEXTENSIBLE wfx = {};
    wfx.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
    wfx.Format.nChannels = (WORD)m_channels;
    wfx.Format.nSamplesPerSec = m_rate;
    wfx.Format.wBitsPerSample = 32;
    wfx.Format.nBlockAlign = (WORD)(m_channels * 4);
    wfx.Format.nAvgBytesPerSec = m_rate * wfx.Format.nBlockAlign;
    wfx.Format.cbSize = sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX);
    wfx.Samples.wValidBitsPerSample = 32;
    wfx.dwChannelMask = m_channels == 1 ? SPEAKER_FRONT_CENTER : (SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT);
    wfx.SubFormat = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;

    if (SUCCEEDED(hr))
        hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED,
                                AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                                1'000'000 /* 100 ms */, 0, &wfx.Format, nullptr);
    if (SUCCEEDED(hr)) hr = client->GetService(IID_PPV_ARGS(&capture));
    if (SUCCEEDED(hr)) hr = client->Start();

    if (FAILED(hr))
    {
        // E_ACCESSDENIED usually means Windows privacy settings block microphone access for desktop apps
        printf("[mic] start failed 0x%08X%s\n", hr, hr == E_ACCESSDENIED ? " (check Settings > Privacy > Microphone)" : "");
        m_state = -1;
        CoUninitialize();
        return;
    }
    printf("[mic] recording%s\n", m_deviceId.empty() ? " (default microphone)" : "");
    m_state = 1;

    const size_t maxQueued = (size_t)m_rate * m_channels / 5;   // keep at most 200 ms waiting

    while (m_running)
    {
        Sleep(10);
        UINT32 packetFrames = 0;
        while (SUCCEEDED(capture->GetNextPacketSize(&packetFrames)) && packetFrames > 0)
        {
            BYTE* data = nullptr;
            UINT32 frames = 0;
            DWORD flags = 0;
            if (FAILED(capture->GetBuffer(&data, &frames, &flags, nullptr, nullptr))) break;

            {
                std::lock_guard<std::mutex> g(m_lock);
                const float* s = reinterpret_cast<const float*>(data);
                size_t count = (size_t)frames * m_channels;
                bool silent = (flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0;
                for (size_t i = 0; i < count; i++) m_queue.push_back(silent ? 0.0f : s[i]);
                while (m_queue.size() > maxQueued) m_queue.pop_front();   // don't let it drift behind
            }
            capture->ReleaseBuffer(frames);
        }
    }

    client->Stop();
    CoUninitialize();
    printf("[mic] stopped\n");
}
