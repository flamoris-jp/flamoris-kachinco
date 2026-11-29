#include "kinetic_deformation.hpp"
#include <cmath>
#include <stdexcept>

namespace kn_text {
std::vector<vector_command> deform_outline(const std::vector<vector_command>& source,
    const json& clip,int64_t tick,uint32_t unit,uint32_t count,
    size_t& expression_budget,size_t& point_budget) {
    std::vector<vector_command> result;
    double x=0,y=0,begin_x=0,begin_y=0;
    const auto point=[&](char op,double px,double py) {
        if(!point_budget)throw std::invalid_argument("Kinetic deformation point budget exceeded");
        --point_budget;
        auto p=deform_point(clip,tick,unit,count,px,py,expression_budget);
        vector_command c{};c.op=op;c.values[0]=p[0];c.values[1]=p[1];result.push_back(c);
    };
    const auto line=[&](double end_x,double end_y) {
        const double ox=x,oy=y;
        for(int n=1;n<=8;++n){const double t=n/8.0;point('L',ox+(end_x-ox)*t,oy+(end_y-oy)*t);}
        x=end_x;y=end_y;
    };
    for(const auto& c:source) {
        const auto& v=c.values;
        if(c.op=='M'){x=begin_x=v[0];y=begin_y=v[1];point('M',x,y);}
        else if(c.op=='L')line(v[0],v[1]);
        else if(c.op=='C') {
            const double ox=x,oy=y;
            for(int n=1;n<=16;++n) {
                const double t=n/16.0,a=1-t;
                point('L',a*a*a*ox+3*a*a*t*v[0]+3*a*t*t*v[2]+t*t*t*v[4],
                    a*a*a*oy+3*a*a*t*v[1]+3*a*t*t*v[3]+t*t*t*v[5]);
            }
            x=v[4];y=v[5];
        } else if(c.op=='Z') {
            if(x!=begin_x||y!=begin_y)line(begin_x,begin_y);
            vector_command close{};close.op='Z';result.push_back(close);
        } else throw std::invalid_argument("Kinetic unsupported native outline command");
    }
    return result;
}
}
