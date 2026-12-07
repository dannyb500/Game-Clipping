#include "AudioCapture.h"
#include "Clock.h"
#include <mmreg.h>
#include <audioclientactivationparams.h>
#include <wrl/implements.h>
#include <ks.h>
#include <ksmedia.h>
#include <algorithm>
#include <cstdio>

#pragma comment(lib, "mmdevapi.lib")

namespace
{
    // Receives the result of ActivateAudioInterfaceAsync (process loopback is only available that way)
    class ActivateHandler : public Microsoft::WRL::RuntimeClass<
        Microsoft::WRL::RuntimeClassFlags<Microsoft::WRL::ClassicCom>,
        Microsoft::WRL::FtmBase,
        IActivateAudioInterfaceCompletionHandler>
    {
    public:
        HANDLE done = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        HRESULT result = E_FAIL;
        ComPtr<IAudioClient> client;

        ~ActivateHandler() { CloseHandle(done); }

        STDMETHOD(ActivateCompleted)(IActivateAudioInterfaceAsyncOperation* op) override
        {
            HRESULT activateResult = E_FAIL;
            ComPtr<IUnknown> unknown;
            HRESULT hr = op->GetActivateResult(&activateResult, &unknown);
            result = FAILED(hr) ? hr : activateResult;
            if (SUCCEEDED(result)) result = unknown.As(&client);
            SetEvent(done);
            return S_OK;
        }
    };

    // An audio client that captures only one process tree's sound
    HRESULT ActivateProcessLoopback(DWORD processId, ComPtr<IAudioClient>& client)
    {
        AUDIOCLIENT_ACTIVATION_PARAMS params = {};
        params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
        params.ProcessLoopbackParams.TargetProcessId = processId;
        params.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;

        PROPVARIANT pv = {};
        pv.vt = VT_BLOB;
        pv.blob.cbSize = sizeof(params);
        pv.blob.pBlobData = reinterpret_cast<BYTE*>(&params);

        auto handler = Microsoft::WRL::Make<ActivateHandler>();
        ComPtr<IActivateAudioInterfaceAsyncOperation> op;
        HRESULT hr = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient),
                                                 &pv, handler.Get(), &op);
        if (FAILED(hr)) return hr;
        if (WaitForSingleObject(handler->done, 5000) != WAIT_OBJECT_0) return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        if (FAILED(handler->result)) return handler->result;
        client = handler->client;
        return S_OK;
    }
}

bool AudioCapture::Start(Callback onSamples, DWORD processId)
{
    if (m_running) return true;
    m_callback = onSamples;
    m_processId = processId;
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
    WAVEFORMATEX*               format = nullptr;
    WAVEFORMATEX                gameFormat = {};
    HANDLE                      packetEvent = nullptr;
    bool                        isFloat = false;
    HRESULT                     hr;

    if (m_processId != 0)
    {
        // --- Only the game's sound ---
        hr = ActivateProcessLoopback(m_processId, client);

        // This kind of client can't tell us its format, so we choose: 48 kHz stereo float
        gameFormat.wFormatTag = WAVE_FORMAT_IEEE_FLOAT;
        gameFormat.nChannels = 2;
        gameFormat.nSamplesPerSec = 48000;
        gameFormat.wBitsPerSample = 32;
        gameFormat.nBlockAlign = gameFormat.nChannels * 4;
        gameFormat.nAvgBytesPerSec = gameFormat.nSamplesPerSec * gameFormat.nBlockAlign;
        format = &gameFormat;
        isFloat = true;

        // It delivers audio through an event rather than by polling
        packetEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (SUCCEEDED(hr)) hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED,
                                                   AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM,
                                                   2'000'000 /* 200 ms */, 0, format, nullptr);
        if (SUCCEEDED(hr)) hr = client->SetEventHandle(packetEvent);
    }
    else
    {
        // --- Everything you hear (the default output device) ---
        hr = CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_ALL, IID_PPV_ARGS(&enumerator));
        if (SUCCEEDED(hr)) hr = enumerator->GetDefaultAudioEndpoint(eRender, eConsole, &device);
        if (SUCCEEDED(hr)) hr = device->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr, (void**)client.GetAddressOf());
        if (SUCCEEDED(hr)) hr = client->GetMixFormat(&format);
        if (SUCCEEDED(hr))
        {
            isFloat = format->wFormatTag == WAVE_FORMAT_IEEE_FLOAT ||
                      (format->wFormatTag == WAVE_FORMAT_EXTENSIBLE &&
                       reinterpret_cast<WAVEFORMATEXTENSIBLE*>(format)->SubFormat == KSDATAFORMAT_SUBTYPE_IEEE_FLOAT);
        }
        if (SUCCEEDED(hr)) hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK,
                                                   1'000'000 /* 100 ms buffer */, 0, format, nullptr);
    }

    if (SUCCEEDED(hr)) hr = client->GetService(IID_PPV_ARGS(&capture));
    if (SUCCEEDED(hr)) hr = client->Start();

    if (FAILED(hr) || !isFloat)
    {
        printf("[audio] %s init failed 0x%08X\n", m_processId ? "game-only" : "loopback", hr);
        if (format && format != &gameFormat) CoTaskMemFree(format);
        if (packetEvent) CloseHandle(packetEvent);
        m_state = -1;
        CoUninitialize();
        return;
    }

    m_rate = format->nSamplesPerSec;
    m_channels = format->nChannels;
    m_nextTime = Qpc100ns();   // the stream starts now (with silence if nothing is playing)
    printf("[audio] %s ready: %d Hz, %d channels\n", m_processId ? "game-only audio" : "loopback", m_rate, m_channels);
    m_state = 1;

    std::vector<float> zeros;

    // 4. Every 10 ms, collect whatever audio has arrived
    while (m_running)
    {
        if (packetEvent) WaitForSingleObject(packetEvent, 10);   // game-only: wake when audio arrives
        else Sleep(10);

        UINT32 packetFrames = 0;
        while (SUCCEEDED(capture->GetNextPacketSize(&packetFrames)) && packetFrames > 0)
        {
            BYTE* data = nullptr;
            UINT32 frames = 0;
            DWORD  flags = 0;
            UINT64 devicePos = 0, qpcPos = 0;
            if (FAILED(capture->GetBuffer(&data, &frames, &flags, &devicePos, &qpcPos))) break;

            // Some clients don't report a time; then "now" is close enough
            LONGLONG time = qpcPos ? (LONGLONG)qpcPos : Qpc100ns();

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
    if (format != &gameFormat) CoTaskMemFree(format);
    if (packetEvent) CloseHandle(packetEvent);
    CoUninitialize();
    printf("[audio] stopped\n");
}