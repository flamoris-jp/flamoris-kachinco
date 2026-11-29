#pragma once
#include "kinetic_vectors.hpp"
#include "kinetic_program.hpp"

namespace kn_text {
// Native outline coordinates remain immutable in the layout cache. Both drawing
// adapters consume these same sampled, clip-relative script results.
std::vector<vector_command> deform_outline(const std::vector<vector_command>& source,
    const json& clip,int64_t tick,uint32_t unit,uint32_t count,
    size_t& expression_budget,size_t& point_budget);
}
