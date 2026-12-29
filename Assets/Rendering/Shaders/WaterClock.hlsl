#ifndef FFONE_WATER_CLOCK
#define FFONE_WATER_CLOCK

float _FFWorldElapsedSeconds;

// Keep streams, spray, surface waves and the submerged view in phase during
// controlled playback. Standalone previews have no world simulation clock.
float WaterSeconds()
{
    return _FFWorldElapsedSeconds > 0 ? _FFWorldElapsedSeconds : _Time.y;
}

#endif
