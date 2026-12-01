#include "editor_domain.hpp"
#include "pixel_program.hpp"
#include "kinetic_text.hpp"
#include "frame_warp.hpp"
#include "time_math.hpp"
#include <algorithm>
#include <cmath>
#include <limits>
#include <set>
#include <map>
namespace kn_editor {
json error(const std::string& code, const std::string& message, const json& id, const json& path) {
    return {{"code",code},{"severity",0},{"message",message},{"entityId",id},{"path",path}};
}
int64_t integer(const json& v) {
    if (v.is_number_unsigned()) { auto n=v.get<uint64_t>(); if(n>uint64_t(INT64_MAX)) throw std::overflow_error("integer"); return static_cast<int64_t>(n); }
    if (!v.is_number_integer()) throw std::invalid_argument("integer");
    return v.get<int64_t>();
}
int64_t add(int64_t a,int64_t b) {
    if((b>0 && a>INT64_MAX-b)||(b<0 && a<INT64_MIN-b)) throw std::overflow_error("integer");
    return a+b;
}
bool valid_range(int64_t s,int64_t d,int64_t limit) { return s>=0&&d>0&&s<=limit&&d<=limit-s; }
std::string guid(const json& v) {
    if (!v.is_string()) throw std::invalid_argument("guid");
    const std::string s=v.get<std::string>();
    // Project JSON uses System.Text.Json's strict D-format GUID contract.
    if(s.size()!=36) throw std::invalid_argument("guid");
    for(size_t i=0;i<s.size();++i)
        if((i==8||i==13||i==18||i==23)!=(s[i]=='-')) throw std::invalid_argument("guid");
    std::string result;
    for(char c:s) { if(c=='-') continue; if(c>='A'&&c<='F') c=static_cast<char>(c-'A'+'a'); if(!((c>='0'&&c<='9')||(c>='a'&&c<='f'))) throw std::invalid_argument("guid"); result+=c; }
    if(result.size()!=32) throw std::invalid_argument("guid");
    return result.substr(0,8)+"-"+result.substr(8,4)+"-"+result.substr(12,4)+"-"+result.substr(16,4)+"-"+result.substr(20);
}
static const json empty_array=json::array();
static const json null_value=nullptr;
static const json& field(const json& v,const char* name) { auto i=v.find(name); return i==v.end()?null_value:*i; }
static const json& items(const json& v) { return v.is_array()?v:empty_array; }
static bool finite(const json& v) { return v.is_number()&&std::isfinite(v.get<double>()); }
static bool whitespace(uint32_t c) { return (c>=9&&c<=13)||c==32||c==0x85||c==0xa0||c==0x1680||(c>=0x2000&&c<=0x200a)||c==0x2028||c==0x2029||c==0x202f||c==0x205f||c==0x3000; }
static std::pair<size_t,bool> text_info(const json& v) {
    if(!v.is_string()) return {0,true};
    const auto& s=v.get_ref<const std::string&>(); size_t length=0; bool blank=true;
    for(size_t i=0;i<s.size();) {
        uint32_t c=static_cast<unsigned char>(s[i++]);
        if(c>=0xc0) { int count=c<0xe0?1:c<0xf0?2:3; c&=count==1?31:count==2?15:7; while(count-->0&&i<s.size()) c=(c<<6)|(static_cast<unsigned char>(s[i++])&63); }
        length+=c>0xffff?2:1; blank=blank&&whitespace(c);
    }
    return {length,blank};
}
static bool text_ok(const json& v,size_t max,bool allow_blank=false) { auto t=text_info(v); return v.is_string()&&t.first<=max&&(allow_blank||!t.second); }
static bool has_id(const json& values,const json& id) { for(const auto& v:items(values)) if(!v.is_null()&&field(v,"id")==id) return true; return false; }
static bool has_clip(const json& tracks,const json& id) { for(const auto& t:items(tracks)) if(has_id(field(t,"clips"),id)) return true; return false; }
static bool hash(const json& v) { if(!v.is_string()) return false; const auto& s=v.get_ref<const std::string&>(); return s.size()==64&&std::all_of(s.begin(),s.end(),[](char c){return(c>='0'&&c<='9')||(c>='a'&&c<='f')||(c>='A'&&c<='F');}); }
int rate(const json& c) {
    const auto n=c.contains("playbackRate")?integer(c.at("playbackRate")):1;
    if(n!=1&&n!=2&&n!=4&&n!=8) throw rejected{error("INVALID_PLAYBACK_RATE","Playback rate must be 1, 2, 4 or 8.")};
    return static_cast<int>(n);
}
int64_t retime(int64_t tick,int old_rate,int new_rate) {
    // All accepted rates are powers of two; division truncates toward zero.
    if(old_rate<new_rate) return tick/(new_rate/old_rate);
    const auto factor=old_rate/new_rate;
    if(tick<INT64_MIN/factor||tick>INT64_MAX/factor) throw std::overflow_error("retime");
    return tick*factor;
}
int64_t source_duration(const json& c) {
    return c.contains("sourceDurationTicks")&&!c.at("sourceDurationTicks").is_null()?integer(c.at("sourceDurationTicks")):retime(integer(c.at("durationTicks")),rate(c),1);
}
static void retime_curves(json& clip,int old_rate,int new_rate) {
    if(clip["audio"].contains("volumePoints")) for(auto& point:clip["audio"]["volumePoints"]) point["tick"]=retime(integer(point.at("tick")),old_rate,new_rate);
    if(clip["appearance"].contains("automation")) for(auto& curve:clip["appearance"]["automation"]) for(auto& point:curve["points"]) point["tick"]=retime(integer(point.at("tick")),old_rate,new_rate);
}
static int64_t title_frame(const json& sequence);
bool valid_frame_warp(const json& w) {
    if(w.is_null()) return true;
    static const char* fields[]={"depthAssetId","maskAssetId","depthOrigin","depthX","depthY","localX","localY","spatialX","spatialY","frequencyHz","phaseTurns"};
    if(!w.is_object()||w.size()!=11) return false;
    try {
        for(const auto key:fields) if(!w.contains(key)) return false;
        for(const char* key:{"depthAssetId","maskAssetId"}) if(!w.at(key).is_null()) {
            if(guid(w.at(key))=="00000000-0000-0000-0000-000000000000") return false;
        }
        for(size_t i=2;i<11;++i) if(!finite(w.at(fields[i]))) return false;
        kn_frame_warp p{w.at("depthOrigin").get<double>(),w.at("depthX").get<double>(),w.at("depthY").get<double>(),
            w.at("localX").get<double>(),w.at("localY").get<double>(),w.at("spatialX").get<double>(),
            w.at("spatialY").get<double>(),w.at("frequencyHz").get<double>(),w.at("phaseTurns").get<double>()};
        return kn_warp::valid(p)&&(!w.at("depthAssetId").is_null()||(p.depth_x==0&&p.depth_y==0));
    } catch(...) {return false;}
}
json default_caption_style() {
    return {{"fontFamily","Yu Gothic"},{"fontSize",45.0},{"color","#FFFFFF"},
        {"outlineColor","#000000"},{"outlineWidth",3.75},{"x",.5},{"y",.9},{"maxWidth",.84},
        {"alignment","Center"},{"verticalAnchor","Bottom"},{"shadowEnabled",false},
        {"shadowColor","#80000000"},{"shadowX",2.0},{"shadowY",2.0}};
}
bool valid_caption_style(const json& v) {
    if(v.is_null()) return true;
    auto defaults=default_caption_style();
    if(!v.is_object()||v.size()!=defaults.size()) return false;
    for(auto it=defaults.begin();it!=defaults.end();++it) if(!v.contains(it.key())) return false;
    const auto& family=v.at("fontFamily");
    if(!family.is_string()||family.get<std::string>().empty()||family.get<std::string>().size()>256) return false;
    for(const auto ch:family.get<std::string>()) if(static_cast<unsigned char>(ch)<32) return false;
    auto number=[&](const char* k,double lo,double hi) {const auto& n=v.at(k);return n.is_number()&&std::isfinite(n.get<double>())&&n.get<double>()>=lo&&n.get<double>()<=hi;};
    if(!number("fontSize",1,500)||!number("outlineWidth",0,100)||!number("x",0,1)||!number("y",0,1)||!number("maxWidth",.05,1)||!number("shadowX",-500,500)||!number("shadowY",-500,500)) return false;
    for(const char* k:{"color","outlineColor","shadowColor"}) {
        if(!v.at(k).is_string()) return false;
        const auto str=v.at(k).get<std::string>();
        if((str.size()!=7&&str.size()!=9)||str[0]!='#') return false;
        for(size_t i=1;i<str.size();++i) if(!((str[i]>='0'&&str[i]<='9')||(str[i]>='a'&&str[i]<='f')||(str[i]>='A'&&str[i]<='F'))) return false;
    }
    return (v.at("alignment")=="Left"||v.at("alignment")=="Center"||v.at("alignment")=="Right")&&
        (v.at("verticalAnchor")=="Top"||v.at("verticalAnchor")=="Center"||v.at("verticalAnchor")=="Bottom")&&v.at("shadowEnabled").is_boolean();
}
json validate(const json& p) {
    json errors=json::array(); std::set<std::string> ids;
    auto e=[&](const char* code,const char* message,const json& id=null_value,const json& path=null_value){errors.push_back(error(code,message,id,path));};
    auto identity=[&](const json& id,const json& name,const char* path){
        const auto key=guid(id);
        if(key=="00000000-0000-0000-0000-000000000000"||!ids.insert(key).second) e("INVALID_ID","ID must be nonempty and globally unique.",id,path);
        if(!text_ok(name,256)) e("INVALID_NAME","Name must contain 1–256 characters.",id,path);
    };
    if(p.is_null()) return json::array({error("PROJECT_REQUIRED","Project is required.")});
    identity(p.at("id"),field(p,"name"),"project");
    if(!field(p,"assets").is_array()||!field(p,"sequences").is_array()) return json::array({error("INVALID_COLLECTION","Assets and sequences must be initialized.",p.at("id"))});
    std::map<std::string,const json*> assets;
    for(const auto& a:p.at("assets")) {
        if(a.is_null()) { e("INVALID_ASSET","Null media asset."); continue; }
        const auto& id=a.at("id"); identity(id,field(a,"name"),"assets"); assets.emplace(guid(id),&a);
        auto kind=integer(a.at("kind"));
        if(kind<0||kind>4) e("INVALID_MEDIA_KIND","Unknown media kind.",id);
        if(!valid_range(0,(integer(a.at("kind"))==2?INT64_MAX:integer(a.at("durationTicks"))))) e("INVALID_MEDIA_DURATION","Media duration must be positive.",id);
        const auto& composition=field(a,"textComposition");const auto& mask=field(a,"maskSourcePath");
        if(kind==3) {
            try { if(!composition.is_string()||composition.get_ref<const std::string&>().size()>16*1024*1024) throw std::invalid_argument("composition");
                auto d=parse(composition.get<std::string>());kn_text::validate(d);if(std::stoll(d.at("durationTicks").get<std::string>())!=integer(a.at("durationTicks"))) throw std::invalid_argument("duration");
            } catch(...) {e("INVALID_TEXT_COMPOSITION","Invalid native text composition or duration.",id);}
        } else if(!composition.is_null()) e("INVALID_TEXT_COMPOSITION","Text state requires KineticText media.",id);
        if(kind==4) {if(!text_ok(mask,32768))e("INVALID_MASK_PAIR","MaskedVideo requires a mask source.",id);}
        else if(!mask.is_null())e("INVALID_MASK_PAIR","Mask source requires MaskedVideo media.",id);
        const auto& path=field(a,"sourcePath"); bool supported=false;
        if(text_ok(path,32768)) {
            const auto s=path.get<std::string>(); auto dot=s.find_last_of('.'); auto slash=s.find_last_of("/\\");
            std::string ext=dot!=std::string::npos&&(slash==std::string::npos||dot>slash)?s.substr(dot):"";
            for(char& c:ext) if(c>='A'&&c<='Z') c=static_cast<char>(c+32);
            supported=s.find('\0')==std::string::npos&&s.find('\r')==std::string::npos&&s.find('\n')==std::string::npos&&s.find("://")==std::string::npos&&
                (kind==0?(ext==".mov"||ext==".mp4"):kind==1?(ext==".wav"||ext==".mp3"||ext==".m4a"):kind==2?(ext==".png"||ext==".jpg"||ext==".jpeg"||ext==".webp"):kind==3?ext==".ktproj":kind==4?ext==".mp4":false);
        }
        if(!supported) e("UNSUPPORTED_MEDIA_SOURCE","Register a local MOV/MP4 video or WAV/MP3/M4A audio path matching its media kind.",id,"sourcePath");
        const auto& rate=field(a,"sampleRate"); const auto& channels=field(a,"channels");
        if((!rate.is_null()&&(integer(rate)<=0||integer(rate)>384000))||(!channels.is_null()&&(integer(channels)<=0||integer(channels)>32))) e("INVALID_AUDIO_METADATA","Invalid sample rate or channel count.",id);
    }
    for(const auto& s:p.at("sequences")) {
        if(s.is_null()) { e("INVALID_SEQUENCE","Null sequence."); continue; }
        const auto& id=s.at("id"); identity(id,field(s,"name"),"sequences"); const auto& settings=field(s,"settings");
        bool good_settings=false;
        if(settings.is_object()) {
            auto w=integer(settings.at("width")),h=integer(settings.at("height")); const auto& fps=settings.at("frameRate");
            auto num=integer(fps.at("numerator")),den=integer(fps.at("denominator"));
            good_settings=num<=INT32_MAX&&den<=INT32_MAX&&kn_time::valid_fps(static_cast<int32_t>(num),static_cast<int32_t>(den))&&((w==1920&&h==1080)||(w==1080&&h==1920));
        }
        if(!good_settings) e("INVALID_SEQUENCE_SETTINGS","Use a landscape/portrait preset and reduced rational FPS between 1 and 240.",id);
        const auto duration=integer(s.at("durationTicks"));
        if(!valid_range(0,duration)) e("INVALID_SEQUENCE_DURATION","Sequence duration must be positive.",id);
        const auto& tracks=field(s,"tracks"); if(!tracks.is_array()) { e("INVALID_COLLECTION","Tracks must be initialized.",id); continue; }
        const auto& clappers=field(s,"clappers"); const auto& recipes=field(s,"recipes");
        if(!clappers.is_array()||!recipes.is_array()) { e("INVALID_AUTHORING","Authoring arrays must be initialized."); continue; }

        const auto& title=field(s,"titleImage");const auto& slot=field(s,"titleSlot");
        if(!title.is_null()) {
            if(!title.is_object()||title.size()!=2||!title.contains("mediaAssetId")||!title.contains("sourceFrameTicks"))
                e("INVALID_TITLE_IMAGE","Title selection requires mediaAssetId and sourceFrameTicks.",id);
            else {
                auto found=assets.find(guid(title.at("mediaAssetId")));
                if(found==assets.end()||integer(found->second->at("kind"))!=2)
                    e("INVALID_TITLE_IMAGE","Title must reference a registered still image.",id);
                if(!title.at("sourceFrameTicks").is_null()&&integer(title.at("sourceFrameTicks"))<0)
                    e("INVALID_TITLE_IMAGE","Captured source tick must be nonnegative.",id);
            }
        }
        if(!slot.is_null()) {
            if(!slot.is_object()||slot.size()!=2||!slot.contains("trackId")||!slot.contains("clipId"))
                e("TITLE_SLOT_INVALID","Title slot requires trackId and clipId.",id);
            else {
                if(guid(slot.at("trackId"))=="00000000-0000-0000-0000-000000000000"||
                    guid(slot.at("clipId"))=="00000000-0000-0000-0000-000000000000")
                    e("TITLE_SLOT_INVALID","Title slot IDs must be nonempty.",id);
                const json* title_lane=nullptr;
                for(const auto& lane:tracks) if(lane.at("id")==slot.at("trackId")) title_lane=&lane;
                if(!title_lane||integer(title_lane->at("kind"))!=0) e("TITLE_SLOT_INVALID","Title video track is missing.",id);
                else {
                    const json* title_clip=nullptr;
                    for(const auto& clip:title_lane->at("clips")) if(clip.at("id")==slot.at("clipId")) title_clip=&clip;
                    if(title.is_null()&&title_clip) e("TITLE_SLOT_INVALID","Empty title selection must have an empty slot.",id);
                    if(!title.is_null()&&(!title_clip||title_clip->at("mediaAssetId")!=title.at("mediaAssetId")||
                        integer(title_clip->at("startTicks"))!=0||integer(title_clip->at("sourceInTicks"))!=0||
                        integer(title_clip->at("durationTicks"))!=title_frame(s)))
                        e("TITLE_SLOT_INVALID","Title clip must retain the selected image and exactly one frame at zero.",id);
                }
            }
        }

        std::set<std::string> names;
        for(const auto& c:clappers) {
            if(c.is_null()) { e("INVALID_CLAPPER","Clapper is null."); continue; }
            const auto& cid=c.at("id"); const auto& name=field(c,"name"); identity(cid,name,"clappers");
            if(!names.insert(name.dump()).second) e("CLAPPER_NAME_CONFLICT","Clapper names must be unique within the sequence.",cid);
            if(!valid_range(integer(c.at("startTicks")),integer(c.at("durationTicks")),duration)) e("INVALID_CLAPPER_RANGE","Clapper must fit the sequence.",cid);
            if(!text_ok(field(c,"notes"),65536,true)) e("INVALID_CLAPPER_NOTES","Invalid Clapper notes.",cid);
            if(!field(c,"targetTrackId").is_null()&&!has_id(tracks,c.at("targetTrackId"))) e("CLAPPER_TRACK_MISSING","Target track not found.",cid);
            if(!field(c,"sourceClipId").is_null()&&!has_clip(tracks,c.at("sourceClipId"))) e("CLAPPER_CLIP_MISSING","Source clip not found.",cid);
            const auto& g=field(c,"geometry");
            if(!g.is_null()) {
                bool good=settings.is_object()&&integer(g.at("kind"))>=0&&integer(g.at("kind"))<=1;
                for(const char* k:{"x","y","width","height"}) good=good&&finite(field(g,k));
                if(good) { auto x=g.at("x").get<double>(),y=g.at("y").get<double>(),w=g.at("width").get<double>(),h=g.at("height").get<double>(); auto sw=settings.at("width").get<double>(),sh=settings.at("height").get<double>();
                    good=x>=0&&y>=0&&x<=sw&&y<=sh&&(integer(g.at("kind"))==0?(w==0&&h==0):(w>0&&h>0&&w<=sw-x&&h<=sh-y)); }
                if(!good) e("INVALID_CLAPPER_GEOMETRY","Use point/rectangle in project pixels.",cid);
            }
        }
        for(const auto& r:recipes) {
            if(r.is_null()) { e("INVALID_RECIPE","Recipe is null."); continue; }
            const auto& rid=r.at("id"); identity(rid,"recipe","recipes");
            if(!has_id(clappers,r.at("clapperId"))) e("RECIPE_CLAPPER_MISSING","Recipe Clapper not found.",rid);
            if(!text_ok(field(r,"source"),65536)||integer(r.at("revision"))<1||field(r,"apiVersion")!="1"||field(r,"rendererVersion")!="1") e("INVALID_RECIPE","Recipe source/version is unsupported.",rid);
        }
        for(const auto& t:tracks) {
            if(t.is_null()) { e("INVALID_TRACK","Null track."); continue; }
            const auto& tid=t.at("id"); identity(tid,field(t,"name"),"tracks"); auto kind=integer(t.at("kind"));
            if(kind<0||kind>3) e("INVALID_TRACK_KIND","Unknown track kind.",tid);
            const auto& clips=field(t,"clips"); const auto& captions=field(t,"captions");
            if(!clips.is_array()||!captions.is_array()) { e("INVALID_COLLECTION","Track items must be initialized.",tid); continue; }
            if((kind>=2&&!clips.empty())||(kind<2&&!captions.empty())) e("TRACK_ITEM_MISMATCH","Caption entries belong to subtitle or edit-note tracks; media clips do not.",tid);
            for(const auto& c:clips) {
                if(c.is_null()) { e("INVALID_CLIP","Null clip."); continue; }
                const auto& cid=c.at("id"); identity(cid,"clip","clips"); auto cd=integer(c.at("durationTicks"));
                auto speed=rate(c);auto span=source_duration(c);
                if(span<=0||cd!=span/speed+(span%speed!=0)) e("INVALID_SOURCE_DURATION","Timeline duration must be the ceiling of source duration / rate.",cid);
                if(!valid_range(integer(c.at("startTicks")),cd,duration)) e("INVALID_TIMELINE_RANGE","Clip must fit inside the sequence.",cid);
                auto it=assets.find(guid(c.at("mediaAssetId")));
                if(it==assets.end()) e("MEDIA_NOT_FOUND","Clip references missing media.",cid,"mediaAssetId");
                else { const auto& a=*it->second; if(!valid_range(integer(c.at("sourceInTicks")),span,(integer(a.at("kind"))==2?INT64_MAX:integer(a.at("durationTicks"))))) e("INVALID_SOURCE_RANGE","Source range must fit inside the registered media.",cid);
                    if((kind==0&&integer(a.at("kind"))!=0&&integer(a.at("kind"))!=2&&integer(a.at("kind"))!=3&&integer(a.at("kind"))!=4)||(kind==1&&integer(a.at("kind"))!=1)) e("TRACK_MEDIA_MISMATCH","Video tracks accept video assets; audio tracks accept audio assets.",cid); }
                const auto& pixel=field(c,"pixelProgram");
                if(!pixel.is_null()) {
                    try {
                        if(kind!=0||!pixel.is_string()||it==assets.end()||integer(it->second->at("kind"))==3)throw std::invalid_argument("visual program");
                        const auto program=kn_pixel::parse(pixel.get<std::string>());
                        for(const auto& input:program.inputs) {
                            auto image=assets.find(input);
                            if(image==assets.end()||integer(image->second->at("kind"))!=2)throw std::invalid_argument("pixel Image input");
                        }
                    }catch(const std::exception&){e("INVALID_PIXEL_PROGRAM","A bounded pixel program on a Video track with registered Image inputs is required.",cid);}
                }
                const auto& warp=field(c,"frameWarp");
                if(!valid_frame_warp(warp)) e("INVALID_FRAME_WARP","Invalid bounded frame-warp descriptor.",cid);
                else if(!warp.is_null()) {
                    if(kind!=0||it==assets.end()||integer(it->second->at("kind"))!=2)
                        e("WARP_IMAGE_REQUIRED","Frame warp requires an Image on a Video track.",cid);
                    for(const char* key:{"depthAssetId","maskAssetId"}) if(!warp.at(key).is_null()) {
                        auto map=assets.find(guid(warp.at(key)));
                        if(map==assets.end()||integer(map->second->at("kind"))!=2)
                            e("WARP_MAP_REQUIRED","Frame-warp maps must reference registered Image assets.",cid,key);
                    }
                }
                const auto& a=field(c,"appearance"); const auto& tr=field(a,"transform");
                bool good=a.is_object()&&tr.is_object()&&integer(a.at("blend"))>=0&&integer(a.at("blend"))<=1&&finite(field(a,"opacity"));
                if(good) good=a.at("opacity").get<double>()>=0&&a.at("opacity").get<double>()<=1;
                for(const char* k:{"x","y","rotationDegrees","scaleX","scaleY"}) good=good&&finite(field(tr,k));
                if(good) good=tr.at("scaleX").get<double>()>0&&tr.at("scaleY").get<double>()>0;
                if(!good) e("INVALID_APPEARANCE","Transform must be finite, scales positive and opacity within [0,1].",cid);
                const auto& automation=field(a,"automation");
                if(!automation.is_null()) {
                    if(!automation.is_array()||automation.size()>6) e("INVALID_AUTOMATION","At most six initialized visual curves are allowed.",cid);
                    else {
                        if(kind!=0&&!automation.empty()) e("PROPERTY_VISUAL_REQUIRED","Property curves belong to visual clips.",cid);
                        std::set<int64_t> properties; std::set<std::string> point_ids;
                        for(const auto& curve:automation) {
                            if(!curve.is_object()||curve.size()!=2||!curve.contains("property")||!curve.contains("points")) {e("INVALID_AUTOMATION","Curve requires property and points.",cid);continue;}
                            auto property=integer(curve.at("property"));const auto& ps=curve.at("points");
                            if(property<0||property>5||!properties.insert(property).second||!ps.is_array()||ps.empty()||ps.size()>4096) {e("INVALID_AUTOMATION","Use distinct supported properties with 1–4096 points.",cid);continue;}
                            int64_t previous=0;bool first=true;
                            for(const auto& point:ps) {
                                if(!point.is_object()||point.size()!=3||!point.contains("id")||!point.contains("tick")||!point.contains("value")) {e("INVALID_PROPERTY_POINT","Point requires id, tick and value.",cid);continue;}
                                const auto key=guid(point.at("id"));auto tick=integer(point.at("tick"));bool valid=finite(field(point,"value"));
                                if(valid) {auto v=point.at("value").get<double>();valid=((property!=2&&property!=3)||v>0)&&(property!=5||(v>=0&&v<=1));}
                                if(!valid||key=="00000000-0000-0000-0000-000000000000"||!point_ids.insert(key).second||(!first&&tick<=previous)) e("INVALID_PROPERTY_POINT","Use unique IDs, strictly ordered ticks, finite values, positive scales and opacity [0,1].",cid);
                                previous=tick;first=false;
                            }
                        }
                    }
                } else if(a.contains("automation")) e("INVALID_AUTOMATION","Automation must be initialized.",cid);
                const auto& audio=field(c,"audio"); bool good_audio=audio.is_object()&&finite(field(audio,"gain"));
                if(good_audio) good_audio=audio.at("gain").get<double>()>=0&&audio.at("gain").get<double>()<=16;
                if(!good_audio) e("INVALID_AUDIO_PROPERTIES","Gain must be finite and within [0,16].",cid);
                const auto& points=field(audio,"volumePoints");
                if(!points.is_null()) {
                    if(!points.is_array()||points.size()>4096) e("INVALID_VOLUME_CURVE","Volume curve must be an initialized array of at most 4096 points.",cid);
                    else {
                        if(kind!=1&&!points.empty()) e("VOLUME_AUDIO_REQUIRED","Volume points belong to audio-track clips.",cid);
                        std::set<std::string> point_ids; int64_t previous=0; bool first=true;
                        for(const auto& point:points) {
                            if(!point.is_object()||point.size()!=3||!point.contains("id")||!point.contains("tick")||!point.contains("multiplier"))
                            { e("INVALID_VOLUME_POINT","Volume point requires only id, tick and multiplier.",cid); continue; }
                            auto key=guid(point.at("id"));auto tick=integer(point.at("tick"));
                            if(key=="00000000-0000-0000-0000-000000000000"||!point_ids.insert(key).second||(!first&&tick<=previous)||
                               !finite(field(point,"multiplier"))||point.at("multiplier").get<double>()<0||point.at("multiplier").get<double>()>16)
                                e("INVALID_VOLUME_POINT","Use clip-scoped unique IDs, strictly ordered ticks and finite multiplier [0,16].",cid);
                            first=false;previous=tick;
                        }
                    }
                } else if(audio.contains("volumePoints")) e("INVALID_VOLUME_CURVE","Volume curve must be initialized.",cid);

            }
            for(const auto& c:captions) {
                if(c.is_null()) { e("INVALID_CAPTION","Null caption."); continue; }
                const auto& cid=c.at("id"); identity(cid,"caption","captions");
                if(!valid_range(integer(c.at("startTicks")),integer(c.at("durationTicks")),duration)) e("INVALID_CAPTION_RANGE","Caption must fit inside the sequence.",cid);
                if(!valid_caption_style(field(c,"style"))) e("INVALID_CAPTION_STYLE","Invalid caption style.",cid);
                if(!text_ok(field(c,"text"),65536)) e("INVALID_CAPTION_TEXT","Caption text must contain 1–65536 characters.",cid);
            }
        }
    }
    std::set<std::string> reserved_ids;
    for(const auto& s:p.at("sequences")) if(!field(s,"titleSlot").is_null()&&field(s,"titleImage").is_null()) {
        const auto key=guid(s.at("titleSlot").at("clipId"));
        if(ids.count(key)||!reserved_ids.insert(key).second)
            e("TITLE_SLOT_INVALID","Reserved clip ID must not belong to another project entity.",s.at("id"));
    }
    for(const auto& a:p.at("assets")) if(a.is_object()&&!field(a,"provenance").is_null()) {
        const auto& pr=a.at("provenance"); const json* recipe=nullptr;
        for(const auto& s:p.at("sequences")) for(const auto& r:items(field(s,"recipes"))) if(r.is_object()&&r.at("id")==pr.at("recipeId")) {recipe=&r; break;}
        if(!recipe||integer(pr.at("recipeRevision"))<1||integer(pr.at("recipeRevision"))>integer(recipe->at("revision"))||!hash(field(pr,"sourceSha256"))||!hash(field(pr,"outputSha256"))) e("INVALID_PROVENANCE","Generated provenance is invalid.",a.at("id"));
    }
    return errors;
}
static void reject(const char* code,const char* message,const json& id=null_value) { throw rejected{error(code,message,id)}; }
static size_t find(const json& array,const json& id,const char* code,const char* message,bool with_id=true) {
    for(size_t i=0;i<array.size();++i) if(array[i].is_object()&&array[i].at("id")==id) return i;
    reject(code,message,with_id?id:null_value); return 0;
}

static int64_t title_frame(const json& sequence) {
    const auto& fps=sequence.at("settings").at("frameRate"); int64_t result=0;
    if(kn_time::rounded(1,static_cast<uint64_t>(KN_TICKS_PER_SECOND)*static_cast<uint64_t>(integer(fps.at("denominator"))),
        static_cast<uint64_t>(integer(fps.at("numerator"))),&result)!=KN_OK) throw std::overflow_error("frame");
    return result;
}
static json* title_track(json& s) {
    if(field(s,"titleSlot").is_null()) return nullptr;
    for(auto& t:s["tracks"]) if(t.at("id")==s.at("titleSlot").at("trackId")) return &t;
    return nullptr;
}
static void sync_title(json& s) {
    auto* t=title_track(s); if(!t) return;
    const auto id=s.at("titleSlot").at("clipId");
    auto& clips=(*t)["clips"];
    auto found=std::find_if(clips.begin(),clips.end(),[&](const json& c){return c.at("id")==id;});
    if(field(s,"titleImage").is_null()) {
        if(found!=clips.end()) clips.erase(found);
        return;
    }
    if(found!=clips.end()) {(*found)["mediaAssetId"]=s.at("titleImage").at("mediaAssetId"); return;}
    clips.push_back({{"id",id},{"mediaAssetId",s.at("titleImage").at("mediaAssetId")},{"startTicks",0},
        {"sourceInTicks",0},{"durationTicks",title_frame(s)},{"enabled",true},
        {"appearance",{{"transform",{{"x",0},{"y",0},{"scaleX",1},{"scaleY",1},{"rotationDegrees",0}}},{"opacity",1},{"blend",0},{"automation",json::array()}}},
        {"audio",{{"gain",1},{"muted",false},{"volumePoints",json::array()}}}});
}
static void shift_content(json& s,int64_t delta,const json& excluded_track=null_value) {
    for(auto& t:s["tracks"]) {
        if(t.at("id")==excluded_track) continue;
        for(auto& c:t["clips"]) c["startTicks"]=add(integer(c.at("startTicks")),delta);
        for(auto& c:t["captions"]) c["startTicks"]=add(integer(c.at("startTicks")),delta);
    }
    for(auto& c:s["clappers"]) c["startTicks"]=add(integer(c.at("startTicks")),delta);
    s["durationTicks"]=add(integer(s.at("durationTicks")),delta);
}

json apply(json p,const json& request) {
    const auto type=request.at("type").get<std::string>(); const auto& c=request.at("value");
    if(type=="CreateProject") { if(!p.is_null()) reject("PROJECT_EXISTS","Use an explicit new session/project replacement first.",p.at("id")); return {{"id",c.at("projectId")},{"name",c.at("name")},{"assets",json::array()},{"sequences",json::array()}}; }
    if(p.is_null()) reject("PROJECT_REQUIRED","Create or open a project first.");
    if(type=="UnregisterMedia") {
        const auto id=c.at("mediaAssetId");
        auto index=find(p.at("assets"),id,"MEDIA_NOT_FOUND","Media asset not found.");
        for(const auto& seq:p.at("sequences")) {
            if(!field(seq,"titleImage").is_null()&&seq.at("titleImage").at("mediaAssetId")==id)
                reject("MEDIA_IN_USE","Media is selected as a title image.",id);
            for(const auto& track:seq.at("tracks")) for(const auto& clip:track.at("clips")) {
                if(clip.at("mediaAssetId")==id) reject("MEDIA_IN_USE","Media is referenced by a timeline clip.",clip.at("id"));
                const auto& pixel=field(clip,"pixelProgram");
                if(!pixel.is_null())for(const auto& input:kn_pixel::parse(pixel.get<std::string>()).inputs)
                    if(input==guid(id))reject("MEDIA_IN_USE","Media is referenced by a pixel program.",clip.at("id"));
                const auto& warp=field(clip,"frameWarp");
                if(!warp.is_null()&&((!warp.at("depthAssetId").is_null()&&guid(warp.at("depthAssetId"))==guid(id))||(!warp.at("maskAssetId").is_null()&&guid(warp.at("maskAssetId"))==guid(id))))
                    reject("MEDIA_IN_USE","Media is referenced by a frame warp.",clip.at("id"));
            }
            // Restricted Recipe inputs are Clappers and source clips; their assets are
            // covered above. Generated provenance points to a Recipe, not another asset.
        }
        p["assets"].erase(p["assets"].begin()+static_cast<json::difference_type>(index)); return p;
    }
    if(type=="SetTextComposition") {
        auto& a=p["assets"][find(p.at("assets"),c.at("mediaAssetId"),"MEDIA_NOT_FOUND","Text asset not found.")];
        if(integer(a.at("kind"))!=3)reject("TEXT_MEDIA_REQUIRED","Choose a KineticText asset.");
        a["textComposition"]=c.at("textComposition");
        try{auto d=parse(c.at("textComposition").get<std::string>());kn_text::validate(d);a["durationTicks"]=std::stoll(d.at("durationTicks").get<std::string>());}
        catch(...){reject("INVALID_TEXT_COMPOSITION","Invalid native text composition.");}
        return p;
    }
    if(type=="RegisterKineticText") {
        if(!c.is_object()||c.size()!=3||!c.contains("mediaAssetId")||!c.contains("name")||!c.contains("textComposition"))
            reject("INVALID_TEXT_REGISTRATION","Only identity, name and embedded text composition are accepted.");
        const auto id=guid(c.at("mediaAssetId"));const auto& text=c.at("textComposition");int64_t duration=0;
        try {
            if(!text.is_string()||text.get_ref<const std::string&>().size()>16*1024*1024) throw std::invalid_argument("composition");
            auto d=parse(text.get<std::string>());kn_text::validate(d);duration=std::stoll(d.at("durationTicks").get<std::string>());
        } catch(...) {reject("INVALID_TEXT_COMPOSITION","Invalid embedded native text composition.",id);}
        p["assets"].push_back({{"id",id},{"name",c.at("name")},{"sourcePath","embedded-"+id+".ktproj"},
            {"kind",3},{"durationTicks",duration},{"sampleRate",nullptr},{"channels",nullptr},
            {"textComposition",text},{"maskSourcePath",nullptr},{"provenance",nullptr}});
        return p;
    }
    if(type=="RegisterMedia") { p["assets"].push_back(c.at("asset")); return p; }
    if(type=="RelinkMedia"||type=="SetGeneratedProvenance") {
        auto& a=p["assets"][find(p.at("assets"),c.at("mediaAssetId"),"MEDIA_NOT_FOUND",type=="RelinkMedia"?"Media asset not found.":"Media not found.",type=="RelinkMedia")];
        if(type=="RelinkMedia") for(const char* k:{"sourcePath","durationTicks","sampleRate","channels"}) a[k]=c.at(k);
        else { if(c.at("provenance").is_null()) reject("INVALID_PROVENANCE","Provenance required."); a["provenance"]=c.at("provenance"); }
        return p;
    }
    if(type=="CreateSequence") { p["sequences"].push_back({{"id",c.at("sequenceId")},{"name",c.at("name")},{"settings",c.at("settings")},{"durationTicks",c.at("durationTicks")},{"tracks",json::array()},{"clappers",json::array()},{"recipes",json::array()}}); return p; }
    const std::set<std::string> supported={"SetTitleImage","ReserveTitleFrame","ReleaseTitleFrame","ApplyCrossfade","AddClapper","UpdateClapper","DeleteClapper","AddRecipe","UpdateRecipe","SetSequenceDuration","AddTrack","InsertClip","MoveClip","RippleReorderClip","TrimClip","SetClipSpeed","SetClipFrameWarp","SetClipPixelProgram","SplitClip","DeleteClip","SetClipProperties","AddClipVolumePoint","UpdateClipVolumePoint","DeleteClipVolumePoint","SetClipPropertyCurve","AddClipPropertyPoint","UpdateClipPropertyPoint","DeleteClipPropertyPoint","SetTrackEnabled","ReorderTrack","SetCaptionStyle","PatchCaptionStyles","AddCaption","UpdateCaption","DeleteCaption"};
    if(!supported.count(type)) reject("UNSUPPORTED_COMMAND","Unknown editing command.");
    auto& s=p["sequences"][find(p.at("sequences"),c.at("sequenceId"),"SEQUENCE_NOT_FOUND","Sequence not found.")];
    if(type=="PatchCaptionStyles") {
        const auto& ids=c.at("captionIds");const auto& patch=c.at("patch");
        if(!ids.is_array()||ids.empty()||ids.size()>4096||!patch.is_object()) reject("INVALID_CAPTION_STYLE","Expected 1-4096 caption IDs and a style patch.");
        const auto defaults=default_caption_style();std::set<std::string> seen;
        for(auto it=patch.begin();it!=patch.end();++it) if(!defaults.contains(it.key())) reject("INVALID_CAPTION_STYLE","Unknown style field.");
        for(const auto& id:ids) {
            if(!seen.insert(guid(id)).second) reject("INVALID_CAPTION_STYLE","Duplicate caption ID.",id);
            json* target=nullptr;
            for(auto& track:s["tracks"]) for(auto& caption:track["captions"]) if(caption.at("id")==id) target=&caption;
            if(!target) reject("CAPTION_NOT_FOUND","Caption not found.",id);
            auto style=field(*target,"style");if(style.is_null()) style=defaults;
            bool changed=false;
            for(auto it=patch.begin();it!=patch.end();++it) if(!it.value().is_null()) {style[it.key()]=it.value();changed=true;}
            if(!valid_caption_style(style)) reject("INVALID_CAPTION_STYLE","Invalid caption style.",id);
            if(changed) (*target)["style"]=style;
        }
    }
    else if(type=="SetTitleImage") {
        s["titleImage"]=c.at("selection"); sync_title(s);
    }
    else if(type=="ReserveTitleFrame") {
        if(!field(s,"titleSlot").is_null()) return p;
        const auto delta=title_frame(s);
        shift_content(s,delta);
        s["titleSlot"]={{"trackId",c.at("trackId")},{"clipId",c.at("clipId")}};
        s["tracks"].push_back({{"id",c.at("trackId")},{"name","Title · 1 frame"},{"kind",0},{"enabled",true},{"clips",json::array()},{"captions",json::array()}});
        sync_title(s);
    }
    else if(type=="ReleaseTitleFrame") {
        if(field(s,"titleSlot").is_null()) return p;
        const auto track_id=s.at("titleSlot").at("trackId"),clip_id=s.at("titleSlot").at("clipId");
        auto* t=title_track(s);
        if(!t) reject("TITLE_SLOT_INVALID","Title track is missing.");
        for(const auto& clip:(*t)["clips"]) if(clip.at("id")!=clip_id) reject("TITLE_SLOT_IN_USE","Move other clips off the title track before releasing it.");
        if(!(*t)["captions"].empty()) reject("TITLE_SLOT_IN_USE","Title track contains captions.");
        shift_content(s,-title_frame(s),track_id);
        auto index=find(s.at("tracks"),track_id,"TRACK_NOT_FOUND","Title track not found.");
        s["tracks"].erase(s["tracks"].begin()+static_cast<json::difference_type>(index));
        s["titleSlot"]=nullptr;
    }
    else if(type=="ApplyCrossfade") {
        json* incoming=nullptr; json* outgoing=nullptr; size_t in_track=0,out_track=0;
        for(size_t i=0;i<s["tracks"].size();++i) for(auto& clip:s["tracks"][i]["clips"]) {
            if(clip.at("id")==c.at("incomingClipId")) {incoming=&clip;in_track=i;}
            if(clip.at("id")==c.at("outgoingClipId")) {outgoing=&clip;out_track=i;}
        }
        if(!incoming||!outgoing||incoming==outgoing) reject("CLIP_NOT_FOUND","Choose two different video clips.");
        auto& in=*incoming;auto& out=*outgoing;
        const auto duration=integer(c.at("durationTicks")),start=integer(in.at("startTicks"));
        if(integer(s["tracks"][in_track].at("kind"))!=0||integer(s["tracks"][out_track].at("kind"))!=0||
            in_track<out_track||integer(out.at("startTicks"))>=start||!in.at("enabled").get<bool>()||!out.at("enabled").get<bool>()||
            !s["tracks"][in_track].at("enabled").get<bool>()||!s["tracks"][out_track].at("enabled").get<bool>()||
            integer(in.at("appearance").at("blend"))!=0)
            reject("CROSSFADE_ORDER","Incoming must be a later, enabled Normal video layer above outgoing.");
        if(duration<=0||duration>integer(in.at("durationTicks"))) reject("CROSSFADE_DURATION","Fade must fit the incoming clip.");
        const auto old_end=add(integer(out.at("startTicks")),integer(out.at("durationTicks")));
        if(old_end<start) reject("CROSSFADE_GAP","Close the gap before applying a crossfade.");
        auto& appearance=in["appearance"];
        if(!appearance.contains("automation")) appearance["automation"]=json::array();
        auto& curves=appearance["automation"];
        for(const auto& curve:curves) if(integer(curve.at("property"))==5)
            reject("CROSSFADE_OPACITY_IN_USE","Edit or clear the existing opacity curve before applying a new fade.");
        const auto end=add(start,duration);
        if(old_end<end) {
            const auto extension=end-old_end;
            out["sourceDurationTicks"]=add(source_duration(out),retime(extension,rate(out),1));
            out["durationTicks"]=add(integer(out.at("durationTicks")),extension);
        }
        curves.push_back({{"property",5},{"points",json::array({
            {{"id",c.at("startPointId")},{"tick",0},{"value",0}},
            {{"id",c.at("endPointId")},{"tick",duration},{"value",appearance.at("opacity")}}
        })}});
        std::stable_sort(curves.begin(),curves.end(),[](const json& a,const json& b){return integer(a.at("property"))<integer(b.at("property"));});
    }
    else if(type=="SetSequenceDuration") s["durationTicks"]=c.at("durationTicks");
    else if(type=="AddTrack") s["tracks"].push_back({{"id",c.at("trackId")},{"name",c.at("name")},{"kind",c.at("kind")},{"enabled",true},{"clips",json::array()},{"captions",json::array()}});
    else if(type=="AddClapper"||type=="AddRecipe") s[type=="AddClapper"?"clappers":"recipes"].push_back(c.at(type=="AddClapper"?"clapper":"recipe"));
    else if(type=="UpdateClapper"||type=="DeleteClapper"||type=="UpdateRecipe") {
        bool clapper=type!="UpdateRecipe"; auto& values=s[clapper?"clappers":"recipes"];
        const json& value=field(c,clapper?"clapper":"recipe");
        if(type!="DeleteClapper"&&value.is_null()&&values.empty()) reject(clapper?"CLAPPER_NOT_FOUND":"RECIPE_NOT_FOUND",clapper?"Clapper not found.":"Recipe not found.");
        if(type!="DeleteClapper"&&value.is_null()) reject(clapper?"INVALID_CLAPPER":"INVALID_RECIPE",clapper?"Clapper required.":"Recipe required.");
        auto index=find(values,type=="DeleteClapper"?c.at("clapperId"):value.at("id"),clapper?"CLAPPER_NOT_FOUND":"RECIPE_NOT_FOUND",clapper?"Clapper not found.":"Recipe not found.",false);
        if(type=="DeleteClapper") values.erase(values.begin()+static_cast<json::difference_type>(index));
        else { if(!clapper&&integer(value.at("revision"))!=(integer(values[index].at("revision"))==INT32_MAX?INT32_MIN:integer(values[index].at("revision"))+1)) reject("RECIPE_REVISION_CONFLICT","Recipe revision must advance once."); values[index]=value; }
    }
    else if(type=="InsertClip"||type=="SetTrackEnabled"||type=="ReorderTrack"||type=="AddCaption") {
        auto index=find(s.at("tracks"),c.at("trackId"),"TRACK_NOT_FOUND","Track not found.");
        if(type=="ReorderTrack") {auto dest=integer(c.at("newIndex")); if(dest<0||uint64_t(dest)>=s.at("tracks").size()) reject("INVALID_TRACK_ORDER","Track index is outside the sequence.",c.at("trackId")); auto value=s["tracks"][index]; auto& tracks=s["tracks"]; tracks.erase(tracks.begin()+static_cast<json::difference_type>(index)); tracks.insert(tracks.begin()+static_cast<json::difference_type>(dest),value);}
        else if(type=="SetTrackEnabled") s["tracks"][index]["enabled"]=c.at("enabled");
        else s["tracks"][index][type=="InsertClip"?"clips":"captions"].push_back(c.at(type=="InsertClip"?"clip":"caption"));
    }
    else {
        bool caption=type=="SetCaptionStyle"||type=="UpdateCaption"||type=="DeleteCaption"; auto id=c.at(caption?"captionId":"clipId"); size_t ti=0,ci=0; bool found=false;
        for(;ti<s.at("tracks").size();++ti) {const auto& values=s.at("tracks")[ti].at(caption?"captions":"clips"); for(ci=0;ci<values.size();++ci) if(values[ci].at("id")==id) {found=true; break;} if(found) break;}
        if(!found) reject(caption?"CAPTION_NOT_FOUND":"CLIP_NOT_FOUND",caption?"Caption not found.":"Clip not found.",id);
        auto& values=s["tracks"][ti][caption?"captions":"clips"];
        if(type=="DeleteClip"||type=="DeleteCaption") values.erase(values.begin()+static_cast<json::difference_type>(ci));
        else if(type=="RippleReorderClip") {
            if(integer(s["tracks"][ti].at("kind"))==2)
                reject("TRACK_MEDIA_MISMATCH","Choose a video or audio track.",id);
            std::vector<size_t> order; order.reserve(values.size());
            for(size_t i=0;i<values.size();++i) order.push_back(i);
            std::sort(order.begin(),order.end(),[&](size_t a,size_t b) {
                return integer(values[a].at("startTicks"))<integer(values[b].at("startTicks"));
            });
            auto start=[&](size_t i) {return integer(values[order[i]].at("startTicks"));};
            auto end=[&](size_t i) {const auto& v=values[order[i]];return add(integer(v.at("startTicks")),integer(v.at("durationTicks")));};
            for(size_t i=1;i<order.size();++i) if(end(i-1)>start(i))
                reject("CLIP_OVERLAP","Ripple reordering requires a non-overlapping lane.",id);
            size_t origin=0; while(order[origin]!=ci) ++origin;
            size_t first=origin,last=origin;
            while(first>0&&end(first-1)==start(first)) --first;
            while(last+1<order.size()&&end(last)==start(last+1)) ++last;
            const auto& before=c.at("beforeClipId"); size_t destination=last+1;
            if(!before.is_null()) {
                destination=first;
                while(destination<=last&&values[order[destination]].at("id")!=before) ++destination;
                if(destination>last) reject("RIPPLE_GAP","Insertion must stay within the contiguous run.",id);
            }
            if(destination==origin||destination==origin+1)
                reject("REORDER_UNCHANGED","This insertion does not change clip order.",id);
            const auto anchor=start(first); const auto moved=order[origin];
            order.erase(order.begin()+static_cast<std::vector<size_t>::difference_type>(origin));
            if(destination>origin) --destination;
            order.insert(order.begin()+static_cast<std::vector<size_t>::difference_type>(destination),moved);
            auto cursor=anchor;
            for(size_t i=first;i<=last;++i) {
                auto& clip=values[order[i]]; clip["startTicks"]=cursor;
                cursor=add(cursor,integer(clip.at("durationTicks")));
            }
        }
        else if(type=="MoveClip") {json value=values[ci]; values.erase(values.begin()+static_cast<json::difference_type>(ci)); value["startTicks"]=c.at("startTicks"); auto target=find(s.at("tracks"),c.at("targetTrackId"),"TRACK_NOT_FOUND","Track not found."); s["tracks"][target]["clips"].push_back(value);}
        else if(type=="SplitClip") { auto& clip=values[ci]; auto split=integer(c.at("splitTicks")),start=integer(clip.at("startTicks")),duration=integer(clip.at("durationTicks")); if(split<=start||split>=add(start,duration)) reject("INVALID_SPLIT","Split must be strictly inside the clip.",id); auto left=split-start; auto sourceLeft=retime(left,rate(clip),1);auto span=source_duration(clip); json right=clip; if(rate(clip)!=1||(clip.contains("sourceDurationTicks")&&!clip.at("sourceDurationTicks").is_null())) {clip["sourceDurationTicks"]=sourceLeft;right["sourceDurationTicks"]=span-sourceLeft;} clip["durationTicks"]=left; right["id"]=c.at("rightClipId"); right["startTicks"]=split; right["sourceInTicks"]=add(integer(clip.at("sourceInTicks")),sourceLeft); right["durationTicks"]=duration-left; if(right["audio"].contains("volumePoints")) for(auto& point:right["audio"]["volumePoints"]) point["tick"]=add(integer(point.at("tick")),-left); if(right["appearance"].contains("automation")) for(auto& curve:right["appearance"]["automation"]) for(auto& point:curve["points"]) point["tick"]=add(integer(point.at("tick")),-left); values.push_back(right);}
        else if(type=="SetClipSpeed") {
            auto& clip=values[ci];auto span=source_duration(clip);const auto old_rate=rate(clip);
            json requested={{"playbackRate",c.at("playbackRate")}};const auto next_rate=rate(requested);
            const auto old_duration=integer(clip.at("durationTicks"));
            retime_curves(clip,old_rate,next_rate);clip["playbackRate"]=next_rate;clip["sourceDurationTicks"]=span;
            clip["durationTicks"]=span/next_rate+(span%next_rate!=0);
            const auto next_duration=integer(clip.at("durationTicks")),start=integer(clip.at("startTicks"));
            if(next_duration>old_duration) {
                const auto end=add(start,next_duration);
                for(size_t other=0;other<values.size();++other) if(other!=ci&&integer(values[other].at("startTicks"))<end&&
                    add(integer(values[other].at("startTicks")),integer(values[other].at("durationTicks")))>start)
                    reject("CLIP_OVERLAP","Speed extension overlaps another clip; move it explicitly first.",id);
            }
        }
        else if(type=="TrimClip") {
            auto& target=values[ci];
            if((rate(target)!=1||(target.contains("sourceDurationTicks")&&!target.at("sourceDurationTicks").is_null()))&&(c.at("durationTicks")!=target.at("durationTicks")||c.at("sourceInTicks")!=target.at("sourceInTicks")))
                target["sourceDurationTicks"]=add(source_duration(target),retime(add(integer(c.at("durationTicks")),-integer(target.at("durationTicks"))),rate(target),1));

            if(values[ci]["audio"].contains("volumePoints")&&!values[ci]["audio"]["volumePoints"].empty()) {
                auto source=integer(c.at("sourceInTicks"));
                if(source<0) reject("INVALID_SOURCE_RANGE","Source in must be nonnegative.",id);
                const auto delta=retime(integer(values[ci].at("sourceInTicks"))-source,1,rate(values[ci]));
                for(auto& point:values[ci]["audio"]["volumePoints"]) point["tick"]=add(integer(point.at("tick")),delta);
            }
            if(values[ci]["appearance"].contains("automation")) {
                const auto source=integer(c.at("sourceInTicks"));if(source<0) reject("INVALID_SOURCE_RANGE","Source in must be nonnegative.",id);
                const auto delta=retime(integer(values[ci].at("sourceInTicks"))-source,1,rate(values[ci]));
                for(auto& curve:values[ci]["appearance"]["automation"]) for(auto& point:curve["points"]) point["tick"]=add(integer(point.at("tick")),delta);
            }
            for(const char* k:{"startTicks","sourceInTicks","durationTicks"}) values[ci][k]=c.at(k);
        }
        else if(type=="SetClipPixelProgram") values[ci]["pixelProgram"]=c.at("pixelProgram");
        else if(type=="SetClipFrameWarp") values[ci]["frameWarp"]=c.at("frameWarp");
        else if(type=="SetClipProperties") {
            auto automation=values[ci]["appearance"].value("automation",json::array());
            values[ci]["enabled"]=c.at("enabled");values[ci]["appearance"]=c.at("appearance");
            values[ci]["appearance"]["automation"]=automation;
            values[ci]["audio"]["gain"]=c.at("audio").at("gain");values[ci]["audio"]["muted"]=c.at("audio").at("muted");
        }
        else if(type=="AddClipVolumePoint"||type=="UpdateClipVolumePoint"||type=="DeleteClipVolumePoint") {
            if(integer(s["tracks"][ti].at("kind"))!=1) reject("VOLUME_AUDIO_REQUIRED","Volume points belong to audio-track clips.",id);
            auto& audio=values[ci]["audio"];if(!audio.contains("volumePoints")) audio["volumePoints"]=json::array();auto& points=audio["volumePoints"];
            if(type=="AddClipVolumePoint") points.push_back(c.at("point"));
            else {
                auto index=find(points,type=="DeleteClipVolumePoint"?c.at("pointId"):c.at("point").at("id"),"VOLUME_POINT_NOT_FOUND","Volume point not found.");
                if(type=="DeleteClipVolumePoint") points.erase(points.begin()+static_cast<json::difference_type>(index));
                else points[index]=c.at("point");
            }
            std::stable_sort(points.begin(),points.end(),[](const json& a,const json& b){return integer(a.at("tick"))<integer(b.at("tick"));});
        }
        else if(type=="SetClipPropertyCurve") {
            if(integer(s["tracks"][ti].at("kind"))!=0) reject("PROPERTY_VISUAL_REQUIRED","Property curves belong to visual clips.",id);
            const auto& value=c.at("curve");
            if(!value.is_object()||value.size()!=2||!value.contains("property")||!value.contains("points")||!value.at("points").is_array()) reject("INVALID_AUTOMATION","Curve requires property and initialized points.",id);
            const auto property=integer(value.at("property"));
            auto& appearance=values[ci]["appearance"];if(!appearance.contains("automation")) appearance["automation"]=json::array();
            auto& curves=appearance["automation"];
            auto curve=std::find_if(curves.begin(),curves.end(),[&](const json& v){return integer(v.at("property"))==property;});
            if(curve!=curves.end()) curves.erase(curve);
            if(!c.at("curve").at("points").empty()) curves.push_back(c.at("curve"));
            else if(property<0||property>5) reject("INVALID_PROPERTY","Unknown visual property.",id);
            std::stable_sort(curves.begin(),curves.end(),[](const json& a,const json& b){return integer(a.at("property"))<integer(b.at("property"));});
        }
        else if(type=="AddClipPropertyPoint"||type=="UpdateClipPropertyPoint"||type=="DeleteClipPropertyPoint") {
            if(integer(s["tracks"][ti].at("kind"))!=0) reject("PROPERTY_VISUAL_REQUIRED","Property curves belong to visual clips.",id);
            const auto property=integer(c.at("property"));if(property<0||property>5) reject("INVALID_PROPERTY","Unknown visual property.",id);
            auto& appearance=values[ci]["appearance"];if(!appearance.contains("automation")) appearance["automation"]=json::array();
            auto& curves=appearance["automation"];auto curve=std::find_if(curves.begin(),curves.end(),[&](const json& v){return integer(v.at("property"))==property;});
            if(curve==curves.end()) {
                if(type!="AddClipPropertyPoint") reject("PROPERTY_POINT_NOT_FOUND","Property point not found.",id);
                curves.push_back({{"property",property},{"points",json::array()}});curve=curves.end()-1;
            }
            auto& points=(*curve)["points"];
            if(type=="AddClipPropertyPoint") points.push_back(c.at("point"));
            else {
                auto index=find(points,type=="DeleteClipPropertyPoint"?c.at("pointId"):c.at("point").at("id"),"PROPERTY_POINT_NOT_FOUND","Property point not found.");
                if(type=="DeleteClipPropertyPoint") points.erase(points.begin()+static_cast<json::difference_type>(index));else points[index]=c.at("point");
            }
            std::stable_sort(points.begin(),points.end(),[](const json& a,const json& b){return integer(a.at("tick"))<integer(b.at("tick"));});
            if(points.empty()) curves.erase(curve);
            std::stable_sort(curves.begin(),curves.end(),[](const json& a,const json& b){return integer(a.at("property"))<integer(b.at("property"));});
        }
        else if(type=="SetCaptionStyle") values[ci]["style"]=c.at("style");
        else if(type=="UpdateCaption") for(const char* k:{"startTicks","durationTicks","text","enabled"}) values[ci][k]=c.at(k);
    }
    return p;
}
}

