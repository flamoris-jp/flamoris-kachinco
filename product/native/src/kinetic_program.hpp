#pragma once
#include "kinetic_text.hpp"
#include <array>
namespace kn_text {
void validate_program_v2(const json& program);
motion evaluate_program_v2(const json& clip, int64_t tick, uint32_t unit, uint32_t count,size_t* budget=nullptr);
bool has_deformation(const json& clip);
std::array<double,2> deform_point(const json& clip,int64_t tick,uint32_t unit,uint32_t count,
    double x,double y,size_t& budget);
}
