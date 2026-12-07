#include "ClipEngine.h"
#include "Capture.h"
#include "Converter.h"
#include "ToneMapper.h"
#include "Encoder.h"
#include "PacketBuffer.h"
#include "AudioCapture.h"
#include "AudioEncoder.h"
#include "AudioBuffer.h"
#include "Muxer.h"
#include "Clock.h"
#include "WindowCapture.h"
#include "MicCapture.h"
#include "Overlay.h"
#include <string>
#include <windows.h>
#include <cstdio>
#include <cmath>
#include <algorithm>
#include <thread>
#include <atomic>
#include <mutex>
#include <chrono>

// ---------- Settings ----------
static int FPS_OUT = 60;                    // set by Engine_Configure
static int BITRATE = 20'000'000;   // video, bits per second
static const int AUDIO_BITRATE = 192'000;      // 96000, 128000, 160000 or 192000

// ---------- Engine state ----------
static bool              g_audioEnabled = true;
static HWND              g_targetWindow = nullptr;   // the game's window (also picks which monitor to record)
static bool              g_windowOnly = true;        // true = only that window, false = its whole monitor
static HMONITOR          g_monitor = nullptr;        // full screen: a chosen monitor (null = the one the game is on)
static bool              g_audioGameOnly = false;    // true = only the game's sound
static DWORD             g_gamePid = 0;
static MicCapture        g_mic;
static bool              g_micEnabled = false;
static std::wstring      g_micDevice;                 // empty = default microphone
static float             g_micGain = 1.0f;   // game window to record, or null = whole monitor
static std::thread       g_thread;
static std::atomic<bool> g_running = false;
static int               g_clipSeconds = 30;
static std::atomic<int>  g_width = 0, g_height = 0;

static PacketBuffer      g_video;        // encoded video, last ~30 s
static AudioBuffer       g_audioBuf;     // encoded audio, last ~35 s

static AudioCapture      g_audio;
static AudioEncoder      g_aac;           // track 1: game + mic (plays by default)
// With the mic on, two extra tracks so the Editor can mute or balance them later
static AudioEncoder      g_aacGame, g_aacMic;
static bool              g_aacSplitReady = false;
static AudioBuffer       g_bufGame, g_bufMic;
static ComPtr<IMFMediaType> g_aacGameType, g_aacMicType;
static bool              g_aacReady = false;
static LONGLONG          g_audioStart = -1;  // time of the first audio sample
static LONGLONG          g_audioPos = 0;     // sample frames encoded so far
static ComPtr<IMFMediaType> g_aacType;       // copy of the AAC format, for saving
static std::mutex        g_aacTypeLock;

// ---------- Stats for the console ----------
static std::atomic<int>       g_packets = 0;
static std::atomic<long long> g_bytes = 0;
static std::atomic<float>     g_audioPeak = 0.0f;
static std::atomic<int>       g_aacPackets = 0;

// Safety net: if the process exits without Engine_Stop, don't abort()
struct ThreadGuard
{
    ~ThreadGuard()
    {
        if (g_thread.joinable()) { g_running = false; g_thread.detach(); }
    }
};
static ThreadGuard g_threadGuard;

// ================= Audio =================

// Called by AudioCapture on its own thread, with a continuous stream (gaps already filled)
static void OnAudio(const float* samples, UINT32 frames, LONGLONG time)
{
    int channels = g_audio.Channels();
    int rate = g_audio.SampleRate();

    // Mix the microphone in (if on), into our own copy of the samples
    static thread_local std::vector<float> mixed, micOnly;
    const float* gameOnly = samples;
    if (g_micEnabled)
    {
        micOnly.assign((size_t)frames * channels, 0.0f);
        g_mic.MixInto(micOnly.data(), frames, g_micGain);   // the mic on its own
        mixed.assign(samples, samples + (size_t)frames * channels);
        for (size_t i = 0; i < mixed.size(); i++) mixed[i] += micOnly[i];
        samples = mixed.data();
    }

    float peak = 0.0f;
    for (UINT32 i = 0; i < frames * (UINT32)channels; i++)
        peak = (std::max)(peak, fabsf(samples[i]));
    if (peak > g_audioPeak) g_audioPeak = peak;

    // Create the AAC encoder on this thread the first time
    if (!g_aacReady)
    {
        g_aacReady = g_aac.Init(rate, channels, AUDIO_BITRATE);
        if (!g_aacReady) return;

        std::lock_guard<std::mutex> g(g_aacTypeLock);
        MFCreateMediaType(&g_aacType);
        g_aac.OutputType()->CopyAllItems(g_aacType.Get());
    }
    if (g_micEnabled && !g_aacSplitReady)
    {
        g_aacSplitReady = g_aacGame.Init(rate, channels, AUDIO_BITRATE) && g_aacMic.Init(rate, channels, 96000);
        if (g_aacSplitReady)
        {
            std::lock_guard<std::mutex> g(g_aacTypeLock);
            MFCreateMediaType(&g_aacGameType); g_aacGame.OutputType()->CopyAllItems(g_aacGameType.Get());
            MFCreateMediaType(&g_aacMicType);  g_aacMic.OutputType()->CopyAllItems(g_aacMicType.Get());
        }
    }

    // Timestamps: start at the real (QPC) time of the first sample, then count samples.
    // Counting keeps the audio perfectly continuous; the silence filling keeps it on time.
    if (g_audioStart < 0) g_audioStart = time;
    LONGLONG t = g_audioStart + g_audioPos * 10'000'000LL / rate;
    g_audioPos += frames;

    std::vector<AudioPacket> packets;
    g_aac.Encode(samples, frames, t, packets);
    for (auto& p : packets)
    {
        g_aacPackets++;
        g_audioBuf.Push(std::move(p));
    }

    // Separate game and mic tracks, same timestamps
    if (g_micEnabled && g_aacSplitReady)
    {
        packets.clear();
        g_aacGame.Encode(gameOnly, frames, t, packets);
        for (auto& p : packets) g_bufGame.Push(std::move(p));
        packets.clear();
        g_aacMic.Encode(micOnly.data(), frames, t, packets);
        for (auto& p : packets) g_bufMic.Push(std::move(p));
    }
}

// ================= Video =================

// Makes sure 'tex' exists with this size and format (recreates it when they change)
static void EnsureTexture(ID3D11Device* dev, ComPtr<ID3D11Texture2D>& tex, UINT w, UINT h, DXGI_FORMAT format, UINT bind)
{
    if (tex)
    {
        D3D11_TEXTURE2D_DESC d;
        tex->GetDesc(&d);
        if (d.Width == w && d.Height == h && d.Format == format) return;
        tex.Reset();
    }
    D3D11_TEXTURE2D_DESC td = {};
    td.Width = w;  td.Height = h;
    td.MipLevels = 1;  td.ArraySize = 1;
    td.Format = format;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = bind;
    dev->CreateTexture2D(&td, nullptr, &tex);
}

// Does this window cover its whole monitor? (a full-screen or borderless full-screen game)
static bool IsFullscreenWindow(HWND w)
{
    if (!w || !IsWindow(w) || IsIconic(w)) return false;
    RECT r;
    if (!GetWindowRect(w, &r)) return false;
    MONITORINFO mi{ sizeof(mi) };
    if (!GetMonitorInfoW(MonitorFromWindow(w, MONITOR_DEFAULTTONEAREST), &mi)) return false;
    return r.left <= mi.rcMonitor.left && r.top <= mi.rcMonitor.top
        && r.right >= mi.rcMonitor.right && r.bottom >= mi.rcMonitor.bottom;
}

static void CaptureLoop()
{
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);

    // Game window mode, or whole monitor? Either way, use the monitor the game is on
    HWND target = g_targetWindow;
    bool hasTarget = target != nullptr && IsWindow(target);
    // "Game window" mode, but the game is full screen? Then its window IS the monitor: record the
    // monitor instead, which also works for exclusive full screen (window capture can go black there).
    bool wantWindow = hasTarget && g_windowOnly;
    bool windowMode = wantWindow && !IsFullscreenWindow(target);
    if (wantWindow && !windowMode) printf("[engine] game is full screen, recording its monitor\n");
    HMONITOR monitor = hasTarget ? MonitorFromWindow(target, MONITOR_DEFAULTTONEAREST) : nullptr;
    if (!windowMode && g_monitor) monitor = g_monitor;   // the user picked a monitor for full screen

    Capture cap;   // in window mode: only the GPU device (no monitor duplication)
    if (!cap.Init(!windowMode, monitor)) { printf("[engine] capture init failed\n"); CoUninitialize(); return; }

    WindowCapture wcap;
    int outW = cap.Width(), outH = cap.Height();   // video size
    if (windowMode)
    {
        if (wcap.Init(cap.Device(), target, cap.IsHdr()))
        {
            // Video is the window's size (never bigger than the monitor), even numbers for the encoder
            outW = (std::min)(wcap.Width(), cap.Width()) & ~1;
            outH = (std::min)(wcap.Height(), cap.Height()) & ~1;
            if (outW < 64 || outH < 64) { outW = cap.Width() & ~1; outH = cap.Height() & ~1; } // minimised at start
        }
        else
        {
            printf("[engine] window capture failed, recording the whole monitor instead\n");
            windowMode = false;
            wantWindow = false;   // don't keep trying to switch back
            cap = Capture();
            if (!cap.Init(true, monitor)) { printf("[engine] capture init failed\n"); CoUninitialize(); return; }
        }
    }
    g_width = outW;
    g_height = outH;

    Converter conv;
    if (!conv.Init(cap.Device(), outW, outH)) { CoUninitialize(); return; }

    ToneMapper tone;
    if (!tone.Init(cap.Device())) { CoUninitialize(); return; }

    const LONGLONG FRAME_DUR = 10'000'000LL / FPS_OUT;   // one frame in 100ns units

    ComPtr<ID3D11Texture2D> lastFrame;  // latest picture (SDR, BGRA, the source's size). Re-sent when nothing changes.
    ComPtr<ID3D11Texture2D> hdrCopy;    // HDR source copied here so the tone-map shader can read it
    bool hdrLogged = false;

    // Pool of NV12 textures, used in rotation (the encoder may still be reading older ones)
    const int POOL = 8;
    ComPtr<ID3D11Texture2D> pool[POOL];
    for (auto& t : pool) conv.CreateNV12Texture(t);

    Encoder enc;
    bool ok = enc.Init(cap.Device(), outW, outH, FPS_OUT, BITRATE,
        [](EncodedPacket&& p)
        {
            g_packets++;
            g_bytes += p.data.size();
            g_video.Push(std::move(p));
        });
    if (!ok) { printf("[engine] encoder init failed\n"); CoUninitialize(); return; }

    bool haveFrame = false;
    bool windowClosedLogged = false;
    LONGLONG frameIndex = 0;
    LONGLONG startQpc = 0;   // real time of frame 0 (same clock as the audio)
    auto start = std::chrono::steady_clock::now();
    auto lastPrint = start;
    auto lastModeCheck = start;

    while (g_running)
    {
        // When is the next frame due?
        auto nextTick = start + std::chrono::microseconds(frameIndex * 1'000'000 / FPS_OUT);
        auto now = std::chrono::steady_clock::now();
        UINT waitMs = !haveFrame ? 100
            : now < nextTick ? (UINT)std::chrono::duration_cast<std::chrono::milliseconds>(nextTick - now).count()
            : 0;

        // Grab a new picture if one arrives before then
        ComPtr<ID3D11Texture2D> frame;
        UINT fw = 0, fh = 0;
        HRESULT hr;
        if (windowMode)
        {
            hr = wcap.TryGetFrame(frame, fw, fh);
            if (hr != S_OK) Sleep((std::min)(waitMs, 2u));   // window capture has no "wait", so poll gently
        }
        else
        {
            LONGLONG t = 0;
            hr = cap.AcquireFrame(frame, t, waitMs);
            if (hr == S_OK)
            {
                D3D11_TEXTURE2D_DESC d;
                frame->GetDesc(&d);
                fw = d.Width;
                fh = d.Height;
            }
        }

        if (hr == S_OK)
        {
            D3D11_TEXTURE2D_DESC fd;
            frame->GetDesc(&fd);
            D3D11_BOX box = { 0, 0, 0, fw, fh, 1 };   // the part of the texture that is picture

            if (fd.Format == DXGI_FORMAT_R16G16B16A16_FLOAT)
            {
                // HDR: copy into a texture the shader can read, then tone map into lastFrame
                EnsureTexture(cap.Device(), hdrCopy, fw, fh, fd.Format, D3D11_BIND_SHADER_RESOURCE);
                EnsureTexture(cap.Device(), lastFrame, fw, fh, DXGI_FORMAT_B8G8R8A8_UNORM,
                              D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
                cap.Context()->CopySubresourceRegion(hdrCopy.Get(), 0, 0, 0, 0, frame.Get(), 0, &box);
                tone.Process(hdrCopy.Get(), lastFrame.Get(), cap.SdrWhiteNits());
                if (!hdrLogged) { printf("[engine] HDR frames detected, tone mapping on\n"); hdrLogged = true; }
            }
            else
            {
                EnsureTexture(cap.Device(), lastFrame, fw, fh, DXGI_FORMAT_B8G8R8A8_UNORM,
                              D3D11_BIND_RENDER_TARGET | D3D11_BIND_SHADER_RESOURCE);
                cap.Context()->CopySubresourceRegion(lastFrame.Get(), 0, 0, 0, 0, frame.Get(), 0, &box);
            }
            frame.Reset();
            if (!windowMode) cap.ReleaseFrame();

            if (!haveFrame)
            {
                haveFrame = true;
                start = std::chrono::steady_clock::now();
                startQpc = Qpc100ns();
                printf("[engine] first frame received\n");
            }
        }
        else if (!windowMode && hr == DXGI_ERROR_ACCESS_LOST)
        {
            // Resolution change, full-screen switch, UAC prompt, ... Restart recording on the
            // same GPU device so our textures and the encoder keep working; keep the last
            // picture in the meantime. Different sizes are scaled by the converter.
            printf("[engine] screen changed, reconnecting\n");
            if (!cap.Reduplicate()) Sleep(250);
        }

        // The game switched between windowed and full screen: change how we record, without
        // stopping (the replay buffer and encoder keep going; the converter scales to the video size)
        if (wantWindow && !wcap.IsClosed() && std::chrono::steady_clock::now() - lastModeCheck >= std::chrono::milliseconds(500))
        {
            lastModeCheck = std::chrono::steady_clock::now();
            bool fullscreen = IsFullscreenWindow(target);
            if (windowMode && fullscreen)
            {
                wcap.Close();
                if (cap.Reduplicate()) { windowMode = false; printf("[engine] game went full screen, recording its monitor\n"); }
                else wcap.Init(cap.Device(), target, cap.IsHdr());   // couldn't: stay on the window
            }
            else if (!windowMode && !fullscreen && IsWindow(target) && !IsIconic(target))
            {
                cap.StopDuplication();
                if (wcap.Init(cap.Device(), target, cap.IsHdr())) { windowMode = true; printf("[engine] game is windowed again, recording just the window\n"); }
                else cap.Reduplicate();   // couldn't: stay on the monitor
            }
        }

        if (windowMode && wcap.IsClosed() && !windowClosedLogged)
        {
            // The app stops the engine when the game closes; until then, keep the last picture
            printf("[engine] game window closed\n");
            windowClosedLogged = true;
        }

        // Status print, once a second
        now = std::chrono::steady_clock::now();
        if (now - lastPrint >= std::chrono::seconds(1))
        {
            printf("[engine] video %d fps, %.2f MB/s, buffer %.1fs | audio %d pkt/s, peak %.2f, buffer %.1fs\n",
                g_packets.exchange(0), g_bytes.exchange(0) / 1048576.0, g_video.Seconds(),
                g_aacPackets.exchange(0), g_audioPeak.exchange(0.0f), g_audioBuf.Seconds());
            cap.RefreshSdrWhite();
            lastPrint = now;
        }

        if (!haveFrame) continue;

        // Time for the next frame? Convert (and scale) + send to the encoder
        now = std::chrono::steady_clock::now();
        if (now >= nextTick)
        {
            auto& tex = pool[frameIndex % POOL];
            conv.Convert(lastFrame.Get(), tex.Get());
            enc.Submit(tex.Get(), startQpc + frameIndex * FRAME_DUR, FRAME_DUR);
            frameIndex++;

            // If we fell far behind (e.g. the PC stalled), skip ahead instead of catching up
            LONGLONG due = std::chrono::duration_cast<std::chrono::microseconds>(now - start).count() * FPS_OUT / 1'000'000;
            if (due - frameIndex > 6) frameIndex = due;
        }
    }

    enc.Shutdown();
    wcap.Close();
    if (!windowMode) cap.ReleaseFrame();
    CoUninitialize();
}

// ================= Exported functions =================

CLIP_API int Engine_Version() { return 14; }

CLIP_API void Engine_ConfigureMic(int enabled, const wchar_t* deviceId, float volume)
{
    if (g_running) { printf("[engine] ConfigureMic ignored: stop the engine first\n"); return; }
    g_micEnabled = enabled != 0;
    g_micDevice = deviceId ? deviceId : L"";
    g_micGain = (std::max)(0.0f, (std::min)(volume, 4.0f));
}

CLIP_API void Engine_ShowOverlay(const wchar_t* title, const wchar_t* subtitle, int durationMs, int success)
{
    Overlay_Show(title, subtitle, durationMs, success != 0);
}

CLIP_API void Engine_SetCaptureTarget(void* gameWindow, int windowOnly)
{
    g_targetWindow = (HWND)gameWindow;   // used by the next Engine_Start; null = primary monitor
    g_windowOnly = windowOnly != 0;
}

CLIP_API void Engine_SetCaptureMonitor(void* monitor)
{
    g_monitor = (HMONITOR)monitor;       // used by the next Engine_Start; null = follow the game
}

CLIP_API void Engine_ConfigureAudioSource(int gameOnly, unsigned int gameProcessId)
{
    if (g_running) { printf("[engine] ConfigureAudioSource ignored: stop the engine first\n"); return; }
    g_audioGameOnly = gameOnly != 0;
    g_gamePid = gameProcessId;
}

CLIP_API void Engine_Configure(int fps, int bitrateKbps, int recordAudio)
{
    if (g_running) { printf("[engine] Configure ignored: stop the engine first\n"); return; }
    FPS_OUT = (fps >= 10 && fps <= 240) ? fps : 60;
    BITRATE = (bitrateKbps >= 1000) ? bitrateKbps * 1000 : 20'000'000;
    g_audioEnabled = recordAudio != 0;
    printf("[engine] configured: %d fps, %d kbps, audio %s\n", FPS_OUT, BITRATE / 1000, g_audioEnabled ? "on" : "off");
}

CLIP_API int Engine_Start(int clipSeconds)
{
    if (g_running) return 0;
    g_clipSeconds = clipSeconds;

    g_video.SetMaxDuration(clipSeconds * 10'000'000LL);
    g_video.Clear();
    g_audioBuf.SetMaxDuration((clipSeconds + 5) * 10'000'000LL);
    g_audioBuf.Clear();
    g_bufGame.SetMaxDuration((clipSeconds + 5) * 10'000'000LL); g_bufGame.Clear();
    g_bufMic.SetMaxDuration((clipSeconds + 5) * 10'000'000LL);  g_bufMic.Clear();
    g_aacSplitReady = false;

    g_aacReady = false;
    g_audioStart = -1;
    g_audioPos = 0;
    if (!g_audioEnabled)
    {
        printf("[engine] audio is off\n");
    }
    else
    {
        bool audioOk = false;
        if (g_audioGameOnly && g_gamePid != 0)
        {
            audioOk = g_audio.Start(OnAudio, g_gamePid);   // only the game's sound
            if (!audioOk) printf("[engine] game-only audio not available, recording everything you hear instead\n");
        }
        if (!audioOk) audioOk = g_audio.Start(OnAudio, 0);  // everything you hear

        if (!audioOk)
            printf("[engine] audio capture failed, continuing without audio\n");
        else if (g_micEnabled && !g_mic.Start(g_micDevice, g_audio.SampleRate(), g_audio.Channels()))
            printf("[engine] microphone failed, continuing without it\n");
    }

    g_running = true;
    g_thread = std::thread(CaptureLoop);
    printf("[engine] started, buffer = %d seconds\n", clipSeconds);
    return 0;
}

CLIP_API void Engine_Stop()
{
    if (!g_running) return;
    g_running = false;
    if (g_thread.joinable()) g_thread.join();

    g_mic.Stop();
    g_audio.Stop();
    g_aac.Shutdown();
    g_aacGame.Shutdown();
    g_aacMic.Shutdown();
    {
        std::lock_guard<std::mutex> g(g_aacTypeLock);
        g_aacType.Reset();
        g_aacGameType.Reset();
        g_aacMicType.Reset();
    }
    printf("[engine] stopped\n");
}

CLIP_API int Engine_SaveClip(const wchar_t* path)
{
    auto video = g_video.Snapshot();
    if (video.empty()) { printf("[save] buffer is empty\n"); return 1; }

    // Start at the last keyframe that is at least clipSeconds before the end
    LONGLONG end = video.back().time + video.back().duration;
    LONGLONG want = end - g_clipSeconds * 10'000'000LL;
    size_t startIdx = 0;
    for (size_t i = 0; i < video.size(); i++)
        if (video[i].keyframe && video[i].time <= want) startIdx = i;

    LONGLONG clipStart = video[startIdx].time;

    // The audio that covers the same time span
    // Track 1 = game + mic (what players play); with the mic on, 2 = game only, 3 = mic only
    ComPtr<IMFMediaType> aType, gType, mType;
    {
        std::lock_guard<std::mutex> g(g_aacTypeLock);
        aType = g_aacType; gType = g_aacGameType; mType = g_aacMicType;
    }
    std::vector<AudioTrack> tracks;
    tracks.push_back({ g_audioBuf.Range(clipStart, end), aType.Get() });
    if (g_micEnabled && gType && mType)
    {
        tracks.push_back({ g_bufGame.Range(clipStart, end), gType.Get() });
        tracks.push_back({ g_bufMic.Range(clipStart, end), mType.Get() });
    }

    wprintf(L"[save] %.1fs, %zu video packets, %zu audio track(s) -> %s\n",
        (end - clipStart) / 1e7, video.size() - startIdx, tracks.size(), path);

    HRESULT hr = WriteMp4(path, video, startIdx, tracks,
        g_width, g_height, FPS_OUT, BITRATE);
    if (FAILED(hr)) return 2;

    printf("[save] done\n");
    return 0;
}