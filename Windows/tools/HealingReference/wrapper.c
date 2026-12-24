#include "../../../Compositor/Rendering/HealPixels.h"

__declspec(dllexport) int compositor_reference_heal(unsigned char *rgba, const unsigned char *coverage,
    size_t width, size_t height, size_t stride, float opacity, int mode, unsigned int seed) {
    return spot_heal(rgba, coverage, width, height, stride, opacity, mode, seed);
}
