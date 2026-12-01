#pragma once
#include "kachinco_native.h"
#include <cmath>
namespace kn_warp {
inline bool valid(const kn_frame_warp& p) noexcept {
    const auto bound=[](double x,double lo,double hi) {return std::isfinite(x)&&x>=lo&&x<=hi;};
    return bound(p.depth_origin,0,1)&&bound(p.depth_x,-.25,.25)&&bound(p.depth_y,-.25,.25)&&
        bound(p.local_x,-.25,.25)&&bound(p.local_y,-.25,.25)&&bound(p.spatial_x,-64,64)&&
        bound(p.spatial_y,-64,64)&&bound(p.frequency_hz,0,30)&&bound(p.phase_turns,-1,1);
}
}
