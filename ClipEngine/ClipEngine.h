#pragma once

// extern "C" = plain function names C# can find
// __declspec(dllexport) = make it visible outside the DLL
#define CLIP_API extern "C" __declspec(dllexport)

CLIP_API int  Engine_Version();
// Settings used by the next Engine_Start (call while stopped).
// fps: frames per second, bitrateKbps: video quality, recordAudio: 0 = no audio, 1 = game/system audio
CLIP_API void Engine_Configure(int fps, int bitrateKbps, int recordAudio);
// What to record, used by the next Engine_Start:
// gameWindow = the game's window (null = no game: primary monitor).
// windowOnly = 1: only that window; 0: the whole monitor the game is on.
CLIP_API void Engine_SetCaptureTarget(void* gameWindow, int windowOnly);
CLIP_API void Engine_SetCaptureMonitor(void* monitor);   // full screen: a monitor handle, or null = the one the game is on
// Audio source: gameOnly = 1 records only that process's sound (Windows 10 2004+), else everything you hear.
CLIP_API void Engine_ConfigureAudioSource(int gameOnly, unsigned int gameProcessId);
// Microphone mixed into the clip's audio. deviceId: Windows device ID, or empty for the default mic.
CLIP_API void Engine_ConfigureMic(int enabled, const wchar_t* deviceId, float volume);
// "Clip saved" popup over the game. success = 0 shows it as a warning.
CLIP_API void Engine_ShowOverlay(const wchar_t* title, const wchar_t* subtitle, int durationMs, int success);
CLIP_API int  Engine_Start(int clipSeconds);
CLIP_API void Engine_Stop();
CLIP_API int  Engine_SaveClip(const wchar_t* path);