#pragma once

// extern "C" = plain function names C# can find
// __declspec(dllexport) = make it visible outside the DLL
#define CLIP_API extern "C" __declspec(dllexport)

CLIP_API int  Engine_Version();
// Settings used by the next Engine_Start (call while stopped).
// fps: frames per second, bitrateKbps: video quality, recordAudio: 0 = no audio, 1 = game/system audio
CLIP_API void Engine_Configure(int fps, int bitrateKbps, int recordAudio);
// Record only this window (the game), or pass null to record the whole monitor. Used by the next Engine_Start.
CLIP_API void Engine_SetCaptureWindow(void* hwnd);
CLIP_API int  Engine_Start(int clipSeconds);
CLIP_API void Engine_Stop();
CLIP_API int  Engine_SaveClip(const wchar_t* path);