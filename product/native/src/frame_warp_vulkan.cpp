#include "frame_warp_gpu.hpp"
#define VK_NO_PROTOTYPES
#include <vulkan/vulkan.h>
#include "warp_spirv.hpp"
#include "pixel_spirv.hpp"
#include <dlfcn.h>
#include <algorithm>
#include <cstring>
#include <memory>
#include <stdexcept>
#include <string>

#define INSTANCE_FUNCTIONS(X) X(DestroyInstance) X(EnumeratePhysicalDevices) X(GetPhysicalDeviceFeatures) X(GetPhysicalDeviceProperties) X(GetPhysicalDeviceQueueFamilyProperties) X(GetPhysicalDeviceMemoryProperties) X(CreateDevice) X(GetDeviceProcAddr)
#define DEVICE_FUNCTIONS(X) X(DestroyDevice) X(GetDeviceQueue) X(CreateBuffer) X(DestroyBuffer) X(GetBufferMemoryRequirements) X(AllocateMemory) X(FreeMemory) X(BindBufferMemory) X(MapMemory) X(UnmapMemory) X(CreateShaderModule) X(DestroyShaderModule) X(CreateDescriptorSetLayout) X(DestroyDescriptorSetLayout) X(CreatePipelineLayout) X(DestroyPipelineLayout) X(CreateComputePipelines) X(DestroyPipeline) X(CreateCommandPool) X(DestroyCommandPool) X(AllocateCommandBuffers) X(ResetCommandBuffer) X(BeginCommandBuffer) X(EndCommandBuffer) X(CmdCopyBuffer) X(CmdPipelineBarrier) X(CmdBindPipeline) X(CmdBindDescriptorSets) X(CmdPushConstants) X(CmdDispatch) X(CreateDescriptorPool) X(DestroyDescriptorPool) X(AllocateDescriptorSets) X(UpdateDescriptorSets) X(CreateFence) X(DestroyFence) X(ResetFences) X(QueueSubmit) X(WaitForFences) X(DeviceWaitIdle)
namespace {
struct vk_error {VkResult result;};
void check(VkResult r) {if(r!=VK_SUCCESS)throw vk_error{r};}
struct buffer {VkBuffer value=VK_NULL_HANDLE;VkDeviceMemory memory=VK_NULL_HANDLE;VkDeviceSize bytes=0;void* mapped=nullptr;bool populated=false;};
}
struct kn_frame_warp_gpu {
    void* library=nullptr;
    PFN_vkGetInstanceProcAddr GetInstanceProcAddr=nullptr;
#define DECLARE(n) PFN_vk##n n=nullptr;
    INSTANCE_FUNCTIONS(DECLARE)
    DEVICE_FUNCTIONS(DECLARE)
#undef DECLARE
    VkInstance instance=VK_NULL_HANDLE;VkPhysicalDevice physical=VK_NULL_HANDLE;VkDevice device=VK_NULL_HANDLE;VkQueue queue=VK_NULL_HANDLE;
    VkPhysicalDeviceMemoryProperties memory{};VkPhysicalDeviceProperties properties{};
    VkDescriptorSetLayout set_layout=VK_NULL_HANDLE;VkPipelineLayout pipeline_layout=VK_NULL_HANDLE;
    VkShaderModule shader=VK_NULL_HANDLE,pixel_shader=VK_NULL_HANDLE;VkPipeline pipeline=VK_NULL_HANDLE,pixel_pipeline=VK_NULL_HANDLE;
    VkDescriptorPool descriptors=VK_NULL_HANDLE;VkDescriptorSet set=VK_NULL_HANDLE;
    VkCommandPool pool=VK_NULL_HANDLE;VkCommandBuffer command=VK_NULL_HANDLE;VkFence fence=VK_NULL_HANDLE;
    buffer buffers[10];std::vector<double> waves;
    uint64_t budget=0,allocated=64;int32_t width=0,height=0;bool pending=false,poisoned=false;
    std::string name;
    void clear_canvas() noexcept {
        if(!device)return;
        // Never release resources still referenced by a submitted command buffer.
        if(pending&&DeviceWaitIdle) {DeviceWaitIdle(device);pending=false;}
        for(auto& b:buffers) {
            if(b.mapped)UnmapMemory(device,b.memory);
            if(b.value)DestroyBuffer(device,b.value,nullptr);
            if(b.memory)FreeMemory(device,b.memory,nullptr);
            b={};
        }
        std::vector<double>().swap(waves);allocated=64;width=height=0;
    }
    ~kn_frame_warp_gpu() {
        clear_canvas();
        if(device) {
            if(fence)DestroyFence(device,fence,nullptr);
            if(pool)DestroyCommandPool(device,pool,nullptr);
            if(descriptors)DestroyDescriptorPool(device,descriptors,nullptr);
            if(pixel_pipeline)DestroyPipeline(device,pixel_pipeline,nullptr);
            if(pixel_shader)DestroyShaderModule(device,pixel_shader,nullptr);
            if(pipeline)DestroyPipeline(device,pipeline,nullptr);
            if(shader)DestroyShaderModule(device,shader,nullptr);
            if(pipeline_layout)DestroyPipelineLayout(device,pipeline_layout,nullptr);
            if(set_layout)DestroyDescriptorSetLayout(device,set_layout,nullptr);
            if(DestroyDevice)DestroyDevice(device,nullptr);
        }
        if(instance&&DestroyInstance)DestroyInstance(instance,nullptr);
        if(library)dlclose(library);
    }
    void allocate(buffer& b,VkDeviceSize bytes,bool host) {
        VkBufferCreateInfo info{};info.sType=VK_STRUCTURE_TYPE_BUFFER_CREATE_INFO;info.size=bytes;
        info.usage=VK_BUFFER_USAGE_TRANSFER_SRC_BIT|VK_BUFFER_USAGE_TRANSFER_DST_BIT|VK_BUFFER_USAGE_STORAGE_BUFFER_BIT;
        check(CreateBuffer(device,&info,nullptr,&b.value));VkMemoryRequirements req{};GetBufferMemoryRequirements(device,b.value,&req);
        const auto cpu_table=waves.capacity()*sizeof(double);
        if(cpu_table>budget-allocated||req.size>budget-allocated-cpu_table)throw std::length_error("Vulkan frame-warp allocation exceeds payload budget.");
        uint32_t type=UINT32_MAX;VkMemoryPropertyFlags wanted=host?(VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT|VK_MEMORY_PROPERTY_HOST_COHERENT_BIT):VK_MEMORY_PROPERTY_DEVICE_LOCAL_BIT;
        for(int pass=0;pass<(host?2:1)&&type==UINT32_MAX;++pass) {
            const auto flags=wanted|((host&&pass==0)?static_cast<VkMemoryPropertyFlags>(VK_MEMORY_PROPERTY_HOST_CACHED_BIT):0u);
            for(uint32_t i=0;i<memory.memoryTypeCount;++i)if((req.memoryTypeBits&(1u<<i))&&(memory.memoryTypes[i].propertyFlags&flags)==flags){type=i;break;}
        }
        if(type==UINT32_MAX)throw std::runtime_error("Vulkan frame warp requires device-local and coherent host memory.");
        VkMemoryAllocateInfo a{};a.sType=VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO;a.allocationSize=req.size;a.memoryTypeIndex=type;
        check(AllocateMemory(device,&a,nullptr,&b.memory));b.bytes=req.size;allocated+=req.size;
        check(BindBufferMemory(device,b.value,b.memory,0));if(host)check(MapMemory(device,b.memory,0,bytes,0,&b.mapped));
    }
    void canvas(int32_t w,int32_t h,uint32_t size) {
        if(w==width&&h==height)return;
        clear_canvas();
        if(kn_warp::payload(size,w,h)>budget)throw std::length_error("Vulkan frame warp exceeds payload budget.");
        const VkDeviceSize wave_bytes=std::max(static_cast<VkDeviceSize>(w+h)*16,VkDeviceSize(4096));
        waves.resize(std::max(static_cast<size_t>(w+h)*2,size_t(512)));
        for(int i=0;i<10;++i)allocate(buffers[i],i==4||i==9?wave_bytes:size,i>=5);
        VkDescriptorBufferInfo infos[5]{};VkWriteDescriptorSet writes[5]{};
        for(uint32_t i=0;i<5;++i) {
            infos[i]={buffers[i].value,0,i==4?wave_bytes:size};writes[i].sType=VK_STRUCTURE_TYPE_WRITE_DESCRIPTOR_SET;
            writes[i].dstSet=set;writes[i].dstBinding=i;writes[i].descriptorCount=1;writes[i].descriptorType=VK_DESCRIPTOR_TYPE_STORAGE_BUFFER;writes[i].pBufferInfo=&infos[i];
        }
        UpdateDescriptorSets(device,5,writes,0,nullptr);width=w;height=h;
    }
    void barrier(VkPipelineStageFlags from,VkPipelineStageFlags to,VkAccessFlags reads,VkAccessFlags writes) {
        VkMemoryBarrier b{};b.sType=VK_STRUCTURE_TYPE_MEMORY_BARRIER;b.srcAccessMask=reads;b.dstAccessMask=writes;
        CmdPipelineBarrier(command,from,to,0,1,&b,0,nullptr,0,nullptr);
    }
};
const char* KN_CALL kn_frame_warp_gpu_diagnostic() noexcept {return kn_warp::gpu_error;}
const char* KN_CALL kn_frame_warp_gpu_device(const kn_frame_warp_gpu* p) noexcept {return p?p->name.c_str():"";}
uint64_t KN_CALL kn_frame_warp_gpu_bytes(const kn_frame_warp_gpu* p) noexcept {return p?p->allocated+p->waves.capacity()*sizeof(double):0;}
void KN_CALL kn_frame_warp_gpu_destroy(kn_frame_warp_gpu* p) noexcept {delete p;}

int32_t KN_CALL kn_frame_warp_gpu_create(uint64_t budget,int32_t software,kn_frame_warp_gpu** output) noexcept {
    if(!output)return KN_INVALID_ARGUMENT;
    *output=nullptr;kn_warp::note("");
    if(budget<1024||budget>kn_warp::max_gpu_budget||(software!=0&&software!=1))return KN_INVALID_ARGUMENT;
    try {
        auto p=std::make_unique<kn_frame_warp_gpu>();p->budget=budget;
        p->library=dlopen("libvulkan.so.1",RTLD_NOW|RTLD_LOCAL);
        if(!p->library){kn_warp::note("Vulkan loader is not installed.");return KN_GPU_UNSUPPORTED;}
        p->GetInstanceProcAddr=reinterpret_cast<PFN_vkGetInstanceProcAddr>(dlsym(p->library,"vkGetInstanceProcAddr"));
        if(!p->GetInstanceProcAddr)throw std::runtime_error("Vulkan loader has no entry point.");
        auto create=reinterpret_cast<PFN_vkCreateInstance>(p->GetInstanceProcAddr(VK_NULL_HANDLE,"vkCreateInstance"));
        VkApplicationInfo app{};app.sType=VK_STRUCTURE_TYPE_APPLICATION_INFO;app.pApplicationName="Kachinco frame warp";app.apiVersion=VK_API_VERSION_1_0;
        VkInstanceCreateInfo ci{};ci.sType=VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO;ci.pApplicationInfo=&app;check(create(&ci,nullptr,&p->instance));
#define LOAD_INSTANCE(n) p->n=reinterpret_cast<PFN_vk##n>(p->GetInstanceProcAddr(p->instance,"vk" #n));if(!p->n)throw std::runtime_error("Missing Vulkan instance function " #n);
        INSTANCE_FUNCTIONS(LOAD_INSTANCE)
#undef LOAD_INSTANCE
        uint32_t count=0;check(p->EnumeratePhysicalDevices(p->instance,&count,nullptr));
        if(count>64)throw std::runtime_error("Unexpected Vulkan device count.");
        std::vector<VkPhysicalDevice> devices(count);if(count)check(p->EnumeratePhysicalDevices(p->instance,&count,devices.data()));
        uint32_t family=UINT32_MAX;
        std::stable_sort(devices.begin(),devices.end(),[&](VkPhysicalDevice a,VkPhysicalDevice b){VkPhysicalDeviceProperties x{},y{};p->GetPhysicalDeviceProperties(a,&x);p->GetPhysicalDeviceProperties(b,&y);return (x.deviceType==VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU)>(y.deviceType==VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU);});
        for(auto candidate:devices) {
            VkPhysicalDeviceFeatures features{};VkPhysicalDeviceProperties properties{};p->GetPhysicalDeviceFeatures(candidate,&features);p->GetPhysicalDeviceProperties(candidate,&properties);
            const bool cpu=properties.deviceType==VK_PHYSICAL_DEVICE_TYPE_CPU;
            const bool hardware=properties.deviceType==VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU||properties.deviceType==VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU||properties.deviceType==VK_PHYSICAL_DEVICE_TYPE_VIRTUAL_GPU;
            if(!features.shaderFloat64||!(software?cpu:hardware)||properties.limits.maxComputeWorkGroupInvocations<64||properties.limits.maxPerStageDescriptorStorageBuffers<5)continue;
            uint32_t n=0;p->GetPhysicalDeviceQueueFamilyProperties(candidate,&n,nullptr);if(n>256)continue;
            std::vector<VkQueueFamilyProperties> qs(n);p->GetPhysicalDeviceQueueFamilyProperties(candidate,&n,qs.data());
            for(uint32_t i=0;i<n;++i)if(qs[i].queueCount&&(qs[i].queueFlags&VK_QUEUE_COMPUTE_BIT)) {p->physical=candidate;p->properties=properties;family=i;break;}
            if(p->physical)break;
        }
        if(!p->physical){kn_warp::note(software?"No Vulkan CPU validation device with FP64.":"No physical Vulkan GPU with FP64; CPU devices are excluded.");return KN_GPU_UNSUPPORTED;}
        p->GetPhysicalDeviceMemoryProperties(p->physical,&p->memory);
        float priority=1;VkDeviceQueueCreateInfo q{};q.sType=VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO;q.queueFamilyIndex=family;q.queueCount=1;q.pQueuePriorities=&priority;
        VkPhysicalDeviceFeatures enabled{};enabled.shaderFloat64=VK_TRUE;
        VkDeviceCreateInfo di{};di.sType=VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO;di.queueCreateInfoCount=1;di.pQueueCreateInfos=&q;di.pEnabledFeatures=&enabled;
        check(p->CreateDevice(p->physical,&di,nullptr,&p->device));
#define LOAD_DEVICE(n) p->n=reinterpret_cast<PFN_vk##n>(p->GetDeviceProcAddr(p->device,"vk" #n));if(!p->n)throw std::runtime_error("Missing Vulkan device function " #n);
        DEVICE_FUNCTIONS(LOAD_DEVICE)
#undef LOAD_DEVICE
        p->GetDeviceQueue(p->device,family,0,&p->queue);
        VkDescriptorSetLayoutBinding bindings[5]{};for(uint32_t i=0;i<5;++i)bindings[i]={i,VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,1,VK_SHADER_STAGE_COMPUTE_BIT,nullptr};
        VkDescriptorSetLayoutCreateInfo li{};li.sType=VK_STRUCTURE_TYPE_DESCRIPTOR_SET_LAYOUT_CREATE_INFO;li.bindingCount=5;li.pBindings=bindings;
        check(p->CreateDescriptorSetLayout(p->device,&li,nullptr,&p->set_layout));
        VkPushConstantRange range{VK_SHADER_STAGE_COMPUTE_BIT,0,64};VkPipelineLayoutCreateInfo pi{};pi.sType=VK_STRUCTURE_TYPE_PIPELINE_LAYOUT_CREATE_INFO;pi.setLayoutCount=1;pi.pSetLayouts=&p->set_layout;pi.pushConstantRangeCount=1;pi.pPushConstantRanges=&range;
        check(p->CreatePipelineLayout(p->device,&pi,nullptr,&p->pipeline_layout));
        VkShaderModuleCreateInfo si{};si.sType=VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;si.codeSize=sizeof(warp_spirv);si.pCode=warp_spirv;
        check(p->CreateShaderModule(p->device,&si,nullptr,&p->shader));
        VkComputePipelineCreateInfo compute{};compute.sType=VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO;compute.layout=p->pipeline_layout;compute.stage.sType=VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;compute.stage.stage=VK_SHADER_STAGE_COMPUTE_BIT;compute.stage.module=p->shader;compute.stage.pName="main";
        check(p->CreateComputePipelines(p->device,VK_NULL_HANDLE,1,&compute,nullptr,&p->pipeline));
        VkDescriptorPoolSize pool_size{VK_DESCRIPTOR_TYPE_STORAGE_BUFFER,5};VkDescriptorPoolCreateInfo dpi{};dpi.sType=VK_STRUCTURE_TYPE_DESCRIPTOR_POOL_CREATE_INFO;dpi.maxSets=1;dpi.poolSizeCount=1;dpi.pPoolSizes=&pool_size;
        check(p->CreateDescriptorPool(p->device,&dpi,nullptr,&p->descriptors));
        VkDescriptorSetAllocateInfo sai{};sai.sType=VK_STRUCTURE_TYPE_DESCRIPTOR_SET_ALLOCATE_INFO;sai.descriptorPool=p->descriptors;sai.descriptorSetCount=1;sai.pSetLayouts=&p->set_layout;
        check(p->AllocateDescriptorSets(p->device,&sai,&p->set));
        VkCommandPoolCreateInfo cpi{};cpi.sType=VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO;cpi.queueFamilyIndex=family;cpi.flags=VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT;
        check(p->CreateCommandPool(p->device,&cpi,nullptr,&p->pool));
        VkCommandBufferAllocateInfo cai{};cai.sType=VK_STRUCTURE_TYPE_COMMAND_BUFFER_ALLOCATE_INFO;cai.commandPool=p->pool;cai.level=VK_COMMAND_BUFFER_LEVEL_PRIMARY;cai.commandBufferCount=1;
        check(p->AllocateCommandBuffers(p->device,&cai,&p->command));
        VkFenceCreateInfo fi{};fi.sType=VK_STRUCTURE_TYPE_FENCE_CREATE_INFO;check(p->CreateFence(p->device,&fi,nullptr,&p->fence));
        p->name=std::string(software?"Vulkan software validation / ":"Vulkan GPU / ")+p->properties.deviceName;*output=p.release();return KN_OK;
    }catch(const vk_error& e){std::snprintf(kn_warp::gpu_error,sizeof(kn_warp::gpu_error),"Vulkan initialization failed (%d).",static_cast<int>(e.result));return KN_GPU_FAILURE;}
    catch(const std::bad_alloc&){return KN_OUT_OF_MEMORY;}
    catch(const std::exception& e){kn_warp::note(e.what());return KN_GPU_FAILURE;}
}
static int32_t render_compute(kn_frame_warp_gpu* p,const kn_pixel_program* program,const uint8_t* source,const uint8_t* depth,const uint8_t* mask,
    uint32_t size,int32_t width,int32_t height,const kn_frame_warp* parameters,int64_t tick,uint8_t* output) noexcept {
    kn_warp::note("");
    if(!p||!(program?kn_pixel::input(program,source,depth,mask,size,width,height,tick,output):kn_warp::valid_gpu_input(source,depth,mask,size,width,height,parameters,tick,output)))return KN_INVALID_ARGUMENT;
    if(p->poisoned){kn_warp::note("Vulkan warp device is disabled after a GPU failure.");return KN_GPU_FAILURE;}
    try {
        if(size>p->properties.limits.maxStorageBufferRange)throw std::length_error("Vulkan storage buffer limit.");
        if(program&&!p->pixel_pipeline) {
            VkShaderModuleCreateInfo si{};si.sType=VK_STRUCTURE_TYPE_SHADER_MODULE_CREATE_INFO;si.codeSize=sizeof(pixel_spirv);si.pCode=pixel_spirv;
            check(p->CreateShaderModule(p->device,&si,nullptr,&p->pixel_shader));
            VkComputePipelineCreateInfo ci{};ci.sType=VK_STRUCTURE_TYPE_COMPUTE_PIPELINE_CREATE_INFO;ci.layout=p->pipeline_layout;
            ci.stage.sType=VK_STRUCTURE_TYPE_PIPELINE_SHADER_STAGE_CREATE_INFO;ci.stage.stage=VK_SHADER_STAGE_COMPUTE_BIT;ci.stage.module=p->pixel_shader;ci.stage.pName="main";
            check(p->CreateComputePipelines(p->device,VK_NULL_HANDLE,1,&ci,nullptr,&p->pixel_pipeline));
        }
        p->canvas(width,height,size);
        auto constants=program?kn_warp::program_constants(*program,tick,p->waves):kn_warp::prepare(*parameters,width,height,tick,depth!=nullptr,mask!=nullptr,p->waves);
        constants.width=static_cast<uint32_t>(width);constants.height=static_cast<uint32_t>(height);
        if(p->allocated+p->waves.capacity()*sizeof(double)>p->budget)throw std::length_error("Vulkan wave table exceeds payload budget.");
        check(p->ResetCommandBuffer(p->command,0));VkCommandBufferBeginInfo begin{};begin.sType=VK_STRUCTURE_TYPE_COMMAND_BUFFER_BEGIN_INFO;begin.flags=VK_COMMAND_BUFFER_USAGE_ONE_TIME_SUBMIT_BIT;
        check(p->BeginCommandBuffer(p->command,&begin));
        p->barrier(VK_PIPELINE_STAGE_HOST_BIT,VK_PIPELINE_STAGE_TRANSFER_BIT,VK_ACCESS_HOST_WRITE_BIT,VK_ACCESS_TRANSFER_READ_BIT);
        const uint8_t* inputs[]={source,depth,mask};
        for(int i=0;i<3;++i) {
            auto& upload=p->buffers[5+i];
            if(!inputs[i]){upload.populated=false;continue;}
            if(!upload.populated||std::memcmp(upload.mapped,inputs[i],size)!=0) {
                std::memcpy(upload.mapped,inputs[i],size);upload.populated=true;VkBufferCopy copy{0,0,size};
                p->CmdCopyBuffer(p->command,upload.value,p->buffers[i].value,1,&copy);
            }
        }
        const size_t wave_bytes=p->waves.size()*sizeof(double);std::memcpy(p->buffers[9].mapped,p->waves.data(),wave_bytes);
        VkBufferCopy copy_wave{0,0,wave_bytes};p->CmdCopyBuffer(p->command,p->buffers[9].value,p->buffers[4].value,1,&copy_wave);
        p->barrier(VK_PIPELINE_STAGE_TRANSFER_BIT,VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,VK_ACCESS_TRANSFER_WRITE_BIT|VK_ACCESS_TRANSFER_READ_BIT,VK_ACCESS_SHADER_READ_BIT|VK_ACCESS_SHADER_WRITE_BIT);
        p->CmdBindPipeline(p->command,VK_PIPELINE_BIND_POINT_COMPUTE,program?p->pixel_pipeline:p->pipeline);p->CmdBindDescriptorSets(p->command,VK_PIPELINE_BIND_POINT_COMPUTE,p->pipeline_layout,0,1,&p->set,0,nullptr);
        p->CmdPushConstants(p->command,p->pipeline_layout,VK_SHADER_STAGE_COMPUTE_BIT,0,sizeof(constants),&constants);
        p->CmdDispatch(p->command,(static_cast<uint32_t>(width)+7)/8,(static_cast<uint32_t>(height)+7)/8,1);
        p->barrier(VK_PIPELINE_STAGE_COMPUTE_SHADER_BIT,VK_PIPELINE_STAGE_TRANSFER_BIT,VK_ACCESS_SHADER_WRITE_BIT,VK_ACCESS_TRANSFER_READ_BIT);
        VkBufferCopy read{0,0,size};p->CmdCopyBuffer(p->command,p->buffers[3].value,p->buffers[8].value,1,&read);
        p->barrier(VK_PIPELINE_STAGE_TRANSFER_BIT,VK_PIPELINE_STAGE_HOST_BIT,VK_ACCESS_TRANSFER_WRITE_BIT,VK_ACCESS_HOST_READ_BIT);
        check(p->EndCommandBuffer(p->command));check(p->ResetFences(p->device,1,&p->fence));
        VkSubmitInfo submit{};submit.sType=VK_STRUCTURE_TYPE_SUBMIT_INFO;submit.commandBufferCount=1;submit.pCommandBuffers=&p->command;
        check(p->QueueSubmit(p->queue,1,&submit,p->fence));p->pending=true;
        auto status=p->WaitForFences(p->device,1,&p->fence,VK_TRUE,UINT64_C(2000000000));
        if(status==VK_TIMEOUT){p->poisoned=true;kn_warp::note("Vulkan frame warp completion timed out.");return KN_TIMEOUT;}
        check(status);p->pending=false;std::memcpy(output,p->buffers[8].mapped,size);return KN_OK;
    }catch(const std::length_error& e){kn_warp::note(e.what());p->poisoned=true;return KN_GPU_BUDGET;}
    catch(const vk_error& e){p->poisoned=true;std::snprintf(kn_warp::gpu_error,sizeof(kn_warp::gpu_error),"Vulkan frame warp failed (%d).",static_cast<int>(e.result));return KN_GPU_FAILURE;}
    catch(const std::bad_alloc&){p->poisoned=true;return KN_OUT_OF_MEMORY;}
    catch(const std::exception& e){p->poisoned=true;kn_warp::note(e.what());return KN_GPU_FAILURE;}
}

int32_t KN_CALL kn_frame_warp_gpu_render(kn_frame_warp_gpu* p,const uint8_t* source,const uint8_t* depth,const uint8_t* mask,
    uint32_t size,int32_t width,int32_t height,const kn_frame_warp* parameters,int64_t tick,uint8_t* output) noexcept {
    return render_compute(p,nullptr,source,depth,mask,size,width,height,parameters,tick,output);
}
int32_t KN_CALL kn_pixel_program_gpu_render(kn_frame_warp_gpu* gpu,const kn_pixel_program* program,const uint8_t* source,
    const uint8_t* one,const uint8_t* two,uint32_t size,int32_t width,int32_t height,int64_t tick,uint8_t* output) noexcept {
    if(!program)return KN_INVALID_ARGUMENT;
    return render_compute(gpu,program,source,one,two,size,width,height,nullptr,tick,output);
}
