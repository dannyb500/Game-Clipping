#pragma once

// A small "Clip saved" popup drawn on top of the game (top-right of the monitor the game is on).
// It never takes focus and clicks go straight through it, so it can't interrupt play.
// Shows over borderless and windowed games; games in true exclusive full screen hide all overlays.
void Overlay_Show(const wchar_t* title, const wchar_t* subtitle, int holdMs, bool success);
