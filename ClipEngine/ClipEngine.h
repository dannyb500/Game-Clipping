#pragma once

// extern "C" = plain function names C# can find
// __declspec(dllexport) = make it visible outside the DLL
#define CLIP_API extern "C" __declspec(dllexport)

CLIP_API int  Engine_Version();
CLIP_API int  Engine_Start(int clipSeconds);
CLIP_API void Engine_Stop();
CLIP_API int  Engine_SaveClip(const wchar_t* path);