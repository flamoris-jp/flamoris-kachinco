#pragma once
#include "kachinco_native.h"
#include <array>
#include <vector>
#include <string>
struct kn_pixel_program {
    std::vector<std::array<uint32_t,8>> code;
    uint32_t output=0,seed=0;
    std::vector<std::string> inputs;
};
namespace kn_pixel {
kn_pixel_program parse(const std::string& document);
inline bool work(const kn_pixel_program& p,int w,int h) noexcept {
    return w>0&&h>0&&w<=8192&&h<=8192&&
        static_cast<uint64_t>(w)*static_cast<uint32_t>(h)*p.code.size()<=268435456;
}
inline bool input(const kn_pixel_program* p,const uint8_t* source,const uint8_t* one,const uint8_t* two,
    uint32_t size,int w,int h,int64_t tick,const uint8_t* output) noexcept {
    return p&&source&&output&&source!=output&&one!=output&&two!=output&&tick>=0&&work(*p,w,h)&&
        static_cast<uint64_t>(w)*static_cast<uint32_t>(h)*4==size&&
        (p->inputs.empty()||one)&&(p->inputs.size()<2||two);
}
}
