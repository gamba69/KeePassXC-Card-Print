using System.Runtime.InteropServices;

namespace KeePassXCCardPrint.Services;

// Windows x64 Vulkan ABI. Only the small public prefixes needed for physical
// device identity are used. Vulkan owns the device; no private FFmpeg fields.
internal static unsafe partial class WindowsVulkanDeviceMap
{
    private const uint SearchSystem32=0x00000800;
    private const uint Vulkan13=(1u<<22)|(3u<<12);
    private const int Properties2=1000059001,IdProperties=1000071004;
    [LibraryImport("kernel32.dll",EntryPoint="LoadLibraryExW",StringMarshalling=StringMarshalling.Utf16,SetLastError=true)]
    private static partial nint Load(string name,nint reserved,uint flags);
    [LibraryImport("KpcVideoBridge.dll",EntryPoint="KpcVideoAdapterLuid")]
    private static partial int ReadLuid(int adapter,out ulong luid);
    [StructLayout(LayoutKind.Sequential)]
    private struct ApplicationInfo
    {
        internal int Type;internal nint Next,Name;internal uint Version;internal nint Engine;internal uint EngineVersion,ApiVersion;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceInfo
    {
        internal int Type;internal nint Next;internal uint Flags;internal ApplicationInfo* Application;
        internal uint Layers;internal nint LayerNames;internal uint Extensions;internal nint ExtensionNames;
    }
    [StructLayout(LayoutKind.Explicit,Size=64)]
    private struct DeviceId
    {
        [FieldOffset(0)] internal int Type;
        [FieldOffset(8)] internal nint Next;
        [FieldOffset(48)] internal ulong Luid;
        [FieldOffset(56)] internal uint NodeMask;
        [FieldOffset(60)] internal uint Valid;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BufferRef {internal nint Buffer,Data;internal nuint Size;}
    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceContext {internal nint Class;internal int Type;internal nint Hardware;}
    [StructLayout(LayoutKind.Sequential)]
    private struct VulkanContext {internal nint Alloc,GetProc,Instance,Physical,Device;}
    private static NetworkCameraException Fail(string reason)=>new(NetworkCameraState.VideoInitializationFailed,"Vulkan adapter mapping / "+reason);
    private static ulong Luid(int adapter)
    {
        try
        {
            int rc=ReadLuid(adapter,out ulong luid);
            if(rc!=0)throw Fail($"DXGI {adapter} / HRESULT 0x{rc:X8}");
            return luid;
        }
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {throw Fail("native bridge unavailable / "+ex.GetType().Name);}
    }
    private static nint Proc(nint get,nint instance,ReadOnlySpan<byte> name)
    {
        if(get==0)throw Fail("vkGetInstanceProcAddr unavailable");
        nint p;fixed(byte* str=name)p=((delegate* unmanaged[Stdcall]<nint,byte*,nint>)get)(instance,str);
        if(p==0)throw Fail("required Vulkan entry point unavailable: "+System.Text.Encoding.ASCII.GetString(name[..^1]));
        return p;
    }
    private static ulong? PhysicalLuid(nint properties,nint physical)
    {
        if(physical==0)return null;
        // VkPhysicalDeviceProperties2 starts with sType/pNext followed by the
        // fixed VkPhysicalDeviceProperties. Reserve aligned storage larger
        // than the complete Vulkan 1.x structure, not just its prefix.
        ulong* storage=stackalloc ulong[512];new Span<ulong>(storage,512).Clear();
        DeviceId id=new(){Type=IdProperties};
        *(int*)storage=Properties2;storage[1]=(ulong)(nuint)(&id);
        ((delegate* unmanaged[Stdcall]<nint,void*,void>)properties)(physical,storage);
        // deviceType at offset 16 + 16 in VkPhysicalDeviceProperties2.
        uint deviceType=*(uint*)((byte*)storage+32);
        return id.Valid!=0&&id.NodeMask!=0&&deviceType!=4?id.Luid:null;
    }
    private static int UniqueIndex(ReadOnlySpan<ulong?> luids,ulong target)
    {
        int result=-1;
        for(int i=0;i<luids.Length;i++)if(luids[i]==target)
        {if(result>=0)return -1;result=i;}
        return result;
    }
    internal static int Resolve(int adapter)
    {
        ulong target=Luid(adapter);
        nint library=Load("vulkan-1.dll",0,SearchSystem32);
        if(library==0)throw Fail($"vulkan-1.dll unavailable / Win32 {Marshal.GetLastPInvokeError()}");
        nint instance=0,destroy=0;
        try
        {
            if(!NativeLibrary.TryGetExport(library,"vkGetInstanceProcAddr",out nint get))throw Fail("vkGetInstanceProcAddr missing");
            var create=(delegate* unmanaged[Stdcall]<InstanceInfo*,nint,nint*,int>)Proc(get,0,"vkCreateInstance\0"u8);
            // The loader exports vkDestroyInstance as a global trampoline;
            // acquire it before allocating an instance so cleanup is guaranteed.
            if(!NativeLibrary.TryGetExport(library,"vkDestroyInstance",out destroy))throw Fail("vkDestroyInstance missing");
            ApplicationInfo app=new(){Type=0,ApiVersion=Vulkan13};
            InstanceInfo info=new(){Type=1,Application=&app};
            int rc=create(&info,0,&instance);
            if(rc!=0||instance==0)throw Fail($"Vulkan 1.3 instance / VkResult {rc}");
            var enumerate=(delegate* unmanaged[Stdcall]<nint,uint*,nint*,int>)Proc(get,instance,"vkEnumeratePhysicalDevices\0"u8);
            nint properties=Proc(get,instance,"vkGetPhysicalDeviceProperties2\0"u8);
            uint count=0;rc=enumerate(instance,&count,null);
            if(rc!=0||count is 0 or >128)throw Fail($"physical device inventory / VkResult {rc}, count {count}");
            nint* devices=stackalloc nint[(int)count];rc=enumerate(instance,&count,devices);
            if(rc!=0||count is 0 or >128)throw Fail($"physical device inventory changed / VkResult {rc}");
            var luids=new ulong?[(int)count];
            for(int i=0;i<luids.Length;i++)luids[i]=PhysicalLuid(properties,devices[i]);
            int index=UniqueIndex(luids,target);
            if(index<0)throw Fail($"DXGI {adapter}: no unique Vulkan physical device LUID");
            return index;
        }
        finally
        {
            if(instance!=0&&destroy!=0)((delegate* unmanaged[Stdcall]<nint,nint,void>)destroy)(instance,0);
            NativeLibrary.Free(library);
        }
    }
    internal static void VerifyCreated(int adapter,nint reference,int type)
    {
        // Recheck the physical device in FFmpeg's own instance: enumerating a
        // different instance is not by itself proof that ordinals are equal.
        if(reference==0)throw Fail("missing AVBufferRef");
        var buffer=(BufferRef*)reference;
        if(buffer->Data==0||buffer->Size<(nuint)sizeof(DeviceContext))throw Fail("invalid AVHWDeviceContext");
        var context=(DeviceContext*)buffer->Data;
        if(context->Type!=type||context->Hardware==0)throw Fail("unexpected FFmpeg device type");
        var vk=(VulkanContext*)context->Hardware;
        if(vk->Instance==0||vk->Physical==0||vk->GetProc==0)throw Fail("incomplete FFmpeg Vulkan context");
        nint properties=Proc(vk->GetProc,vk->Instance,"vkGetPhysicalDeviceProperties2\0"u8);
        if(PhysicalLuid(properties,vk->Physical)!=Luid(adapter))throw Fail("FFmpeg selected a different or unverifiable physical device");
    }
    internal static void Verify()
    {
        if(IntPtr.Size!=8)return;
        if(sizeof(ApplicationInfo)!=48||sizeof(InstanceInfo)!=64||sizeof(DeviceId)!=64||sizeof(BufferRef)!=24||sizeof(DeviceContext)!=24||sizeof(VulkanContext)!=40||
            UniqueIndex(new ulong?[]{null,4,8},8)!=2||UniqueIndex(new ulong?[]{4,4},4)!=-1||UniqueIndex(new ulong?[]{null,4},8)!=-1)
            throw new InvalidDataException("Vulkan ABI / exact physical device identity");
    }
}
