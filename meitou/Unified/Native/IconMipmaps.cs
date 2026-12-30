using System.Buffers;
using System.Numerics;
using Meitou.Data.Ui;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Textures;
using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class IconMipmaps
{
    private static readonly StringComparison Paths=OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static string items="",art="";
    private static bool itemIcons;

    private static UnifiedMod.Options options=null!;
    private static float Bias => options.ItemIconSharpness switch
    {
        "Soft"=>.25f,"Normal"=>0f,"Very Sharp"=>-.75f,_=>-.5f
    };
    private sealed class StoreState { internal float Applied=float.NaN; }
    private static readonly ConditionalWeakTable<UiTextureStore,StoreState> stores=new();
    private static MethodInfo sample=null!;
    private static PropertyInfo version=null!;
    private static readonly Dictionary<SampledTexture,WeakReference<GpuTexture>> aligned=new();

    internal static void Install(ModContext context,UnifiedMod.Options settings)
    {
        options=settings;
        itemIcons=settings.ItemIcons; // Icon source is fixed until restart.
        stores.Clear();
        aligned.Clear();
        string root=Path.GetFullPath(context.Folder);
        items=Path.Combine(root,"items","icons")+Path.DirectorySeparatorChar;
        art=Path.Combine(root,"artwork")+Path.DirectorySeparatorChar;
        var upload=AccessTools.Method(typeof(UiTextureStore),"Upload",[typeof(string),typeof(RgbaImage),typeof(bool)]);
        var sampled=AccessTools.Method(typeof(UiTextureStore),"Sampled",[typeof(GpuTexture)]);
        if (upload==null || sampled==null) return;
        HarmonyMethod Hook(string name)=>new(typeof(IconMipmaps),name);
        context.Harmony.Patch(sampled,postfix:Hook(nameof(Track)),transpiler:Hook(nameof(Filter)));
        var renderer=AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"),"Renderer").PropertyType;
        if (itemIcons)
        {
            sample=sampled;
            version=AccessTools.Property(typeof(UiTextureStore),"TextureVersion");
            context.Harmony.Patch(AccessTools.Method(typeof(UiTextureStore),"PumpDecodedIcons"),prefix:Hook(nameof(Refresh)));
            context.Harmony.Patch(AccessTools.Method(typeof(UiTextureStore),"TryGetIconSampled"),prefix:Hook(nameof(Refresh)));
        }
        if (itemIcons && AccessTools.Field(renderer,"_offset")?.FieldType==typeof(Vector2) &&
            AccessTools.Method(renderer,"RotatedTexture") is {} rotated)
            context.Harmony.Patch(rotated,prefix:Hook(nameof(Align)));
        context.Harmony.Patch(upload,prefix:Hook(nameof(Reduce)),transpiler:Hook(nameof(Generate)));
    }

    // Apply on the rendering thread. Reuse the store's sampler cache, texture
    // views, opacity masks and mip chains. No image reload on a preset change.
    private static void Refresh(UiTextureStore __instance,
        Dictionary<string,(GpuTexture Texture,SampledTexture Sampled)> ____textures)
    {
        var state=stores.GetOrCreateValue(__instance);
        float bias=Bias;
        if (state.Applied==bias) return;
        GpuSampler? sampler=null;
        foreach(var (key,entry) in ____textures)
        {
            if (entry.Texture.IsDisposed || entry.Texture.Desc.Levels<=1 || !IsItem(entry.Texture)) continue;
            aligned.Remove(entry.Sampled);
            sampler??=((SampledTexture)sample.Invoke(__instance,[entry.Texture])!).Sampler;
            var updated=entry.Sampled with {Sampler=sampler.Value};
            ____textures[key]=(entry.Texture,updated);
            aligned[updated]=new(entry.Texture);
        }
        if (sampler!=null) version.SetValue(__instance,(int)version.GetValue(__instance)!+1);
        state.Applied=bias;
    }

    private static bool Ours(string name,bool itemsOnly=false)
    {
        if (!name.StartsWith("file:",StringComparison.Ordinal)) return false;
        string path=name[5..].Replace(Path.AltDirectorySeparatorChar,Path.DirectorySeparatorChar);
        if (!Path.IsPathFullyQualified(path)) return false;
        path=Path.GetFullPath(path);
        if (itemIcons && path.StartsWith(items,Paths)) return true;
        if (itemsOnly) return false;
        if (!path.StartsWith(art,Paths)) return false;
        string file=path[art.Length..];
        return file.StartsWith("nue_icon_",StringComparison.Ordinal) ||
            file is "nue_bg_on.png" or "nue_bg_off.png" or "nue_trash.png" or "window.png"
            or "nue_gear_slots.png" or "nue_gear_slots_light.png" or "nue_build_menu_icons.png"
            or "nue_build_menu_icons_selected.png" or "nue_portrait_bite.png" or "nue_portrait_selection_combat.png";
    }

    // Shrink oversized sources before Meitou creates its opacity mask and GPU
    // allocation. Never keep a parallel resolution cache or alter atlas UVs.
    private static void Reduce(string __0,ref RgbaImage __1)
    {
        if (!Ours(__0)) return;
        int limit=Ours(__0,true) ? 1024 : __0.Contains("nue_gear_slots") ? 576 :
            __0.Contains("nue_build_menu_icons") ? 320 :
            __0.Contains("nue_portrait_selection_combat") ? 128 : 256;
        while (Math.Max(__1.Width,__1.Height)>limit && __1.Width%2==0 && __1.Height%2==0)
        {
            var src=__1;
            var dst=new RgbaImage(src.Width/2,src.Height/2);
            var pixels=src.Pixels;
            for(int y=0;y<dst.Height;y++)
            for(int x=0;x<dst.Width;x++)
            {
                int i=8*(y*src.Width+x),j=i+4*src.Width,k=4*(y*dst.Width+x);
                int a=pixels[i+3],b=pixels[i+7],c=pixels[j+3],d=pixels[j+7],sum=a+b+c+d;
                if (sum==0) continue;
                dst.Pixels[k+3]=(byte)((sum+2)/4);
                for(int channel=0;channel<3;channel++,i++,j++)
                    dst.Pixels[k+channel]=(byte)((a*pixels[i]+b*pixels[i+4]+c*pixels[j]+d*pixels[j+4]+sum/2)/sum);
            }
            __1=dst;
        }
    }

    private static TextureDesc Levels(TextureDesc desc,string name) => !Ours(name) ? desc : desc with
    {
        Levels=1+BitOperations.Log2((uint)Math.Max(desc.Width,desc.Height)),
        Use=desc.Use|TextureUse.TransferSrc
    };

    private static void Write(IGpuUploadBatch batch,GpuTexture texture,int level,int layer,
        in PixelRect region,ReadOnlySpan<byte> pixels)
    {
        batch.Write(texture,level,layer,in region,pixels);
        if (!IsMipmappedIcon(texture)) return;
        if (!IsItem(texture)) batch.Commands.GenerateMips(texture);
        else WriteSharpLevels(batch,texture,pixels);
    }

    // Keep the store's own disposal, upload batch, masks and version tracking.
    private static IEnumerable<CodeInstruction> Generate(IEnumerable<CodeInstruction> instructions)
    {
        var code=instructions.ToList();
        int create=code.FindIndex(i=>i.opcode==OpCodes.Newobj && i.operand is ConstructorInfo ctor &&
            ctor.DeclaringType==typeof(TextureDesc));
        int write=code.FindIndex(i=>i.operand is MethodInfo {Name:"Write"} m &&
            m.DeclaringType==typeof(IGpuUploadBatch) && m.GetParameters().Length==5);
        if (create<0 || write<=create) return code;
        code[write].opcode=OpCodes.Call;
        code[write].operand=AccessTools.Method(typeof(IconMipmaps),nameof(Write));
        code.InsertRange(create+1,[new(OpCodes.Ldarg_1),new(OpCodes.Call,AccessTools.Method(typeof(IconMipmaps),nameof(Levels)))]);
        return code;
    }

    private static bool IsMipmappedIcon(GpuTexture texture) =>
        texture.Desc.Levels>1 && texture.Desc.Name.StartsWith("UI file:",StringComparison.Ordinal) &&
        Ours(texture.Desc.Name[3..]);

    private static bool IsItem(GpuTexture texture) => texture.Desc.Name.StartsWith("UI file:",StringComparison.Ordinal)
        && Ours(texture.Desc.Name[3..],true);

    private static SamplerDesc Trilinear(SamplerDesc original,GpuTexture texture) =>
        IsMipmappedIcon(texture) ? SamplerDesc.Clamped(TextureMinFilter.LinearMipmapLinear,TextureMagFilter.Linear)
            with {LodBias=IsItem(texture) ? Bias : 0f} : original;

    private static void Track(GpuTexture __0,SampledTexture __result)
    {
        if (itemIcons && IsItem(__0))
        {
            if (aligned.Count>=128)
                foreach(var pair in aligned)
                    if (!pair.Value.TryGetTarget(out var live) || live.IsDisposed) aligned.Remove(pair.Key);
            aligned[__result]=new(__0);
        }
        else aligned.Remove(__result);
    }

    // EmitSpriteQuad already snaps ordinary sprites. Snap the pivot of rotated
    // items in screen coordinates without changing the angle or aspect ratio.
    private static void Align(SampledTexture __0,ref UiRect __1,float __3,Vector2 ____offset)
    {
        if (MathF.Abs(__3)<.00001f || !aligned.TryGetValue(__0,out var entry)) return;
        if (!entry.TryGetTarget(out var texture) || texture.IsDisposed) { aligned.Remove(__0); return; }
        float x=__1.X+__1.Width*.5f+____offset.X,y=__1.Y+__1.Height*.5f+____offset.Y;
        __1=__1 with { X=__1.X+MathF.Round(x)-x,Y=__1.Y+MathF.Round(y)-y };
    }

    // GenerateMips has no sharpening parameter. Upload each filtered level
    // directly into the same GPU allocation, keeping the unsharpened chain
    // as the source so halos don't accumulate at smaller sizes.
    private static void WriteSharpLevels(IGpuUploadBatch batch,GpuTexture texture,ReadOnlySpan<byte> src)
    {
        int w=texture.Desc.Width,h=texture.Desc.Height;
        int capacity=4*Math.Max(1,w/2)*Math.Max(1,h/2);
        var scratch=ArrayPool<byte>.Shared.Rent(2*capacity);
        try
        {
            for(int level=1;level<texture.Desc.Levels;level++)
            {
                int nw=Math.Max(1,w/2),nh=Math.Max(1,h/2);
                var reduced=scratch.AsSpan(0,4*nw*nh);
                var filtered=scratch.AsSpan(capacity,reduced.Length);
                // Forward traversal safely reduces in place after level one.
                Downsample(src,w,h,reduced,nw,nh);
                Sharpen(reduced,filtered,nw,nh);
                batch.Write(texture,level,0,new PixelRect(0,0,(uint)nw,(uint)nh),filtered);
                src=reduced;
                w=nw;
                h=nh;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(scratch); }
    }

    // Area weights include the last texel of odd-sized icons. Alpha-weighted
    // RGB keeps invisible background colours out of the silhouette.
    private static void Downsample(ReadOnlySpan<byte> src,int w,int h,Span<byte> dst,int nw,int nh)
    {
        for(int y=0;y<nh;y++)
        for(int x=0;x<nw;x++)
        {
            int left=x*w,top=y*h;
            float r=0,g=0,b=0,a=0;
            for(int j=top/nh;j*nh<top+h;j++)
            for(int i=left/nw;i*nw<left+w;i++)
            {
                int k=4*(j*w+i);
                int dx=Math.Min(left+w,(i+1)*nw)-Math.Max(left,i*nw);
                int dy=Math.Min(top+h,(j+1)*nh)-Math.Max(top,j*nh);
                float weight=(float)dx*dy*src[k+3];
                a+=weight;
                r+=src[k]*weight;
                g+=src[k+1]*weight;
                b+=src[k+2]*weight;
            }
            int p=4*(y*nw+x);
            dst[p+3]=(byte)MathF.Round(a/(w*h));
            float scale=a>0 ? 1/a : 0;
            dst[p]=(byte)MathF.Round(r*scale);
            dst[p+1]=(byte)MathF.Round(g*scale);
            dst[p+2]=(byte)MathF.Round(b*scale);
        }
    }

    private static void Sharpen(ReadOnlySpan<byte> src,Span<byte> dst,int w,int h)
    {
        src.CopyTo(dst);
        int stride=w*4;
        for(int y=1;y<h-1;y++)
        for(int x=1;x<w-1;x++)
        {
            int p=y*stride+4*x;
            if (src[p+3]<224 || src[p-1]<224 || src[p+7]<224 ||
                src[p-stride+3]<224 || src[p+stride+3]<224) continue;
            for(int i=p;i<p+3;i++)
            {
                int detail=4*src[i]-src[i-4]-src[i+4]-src[i-stride]-src[i+stride];
                int delta=Math.Clamp((int)MathF.Round(detail*.05f),-8,8);
                dst[i]=(byte)Math.Clamp(src[i]+delta,0,255);
            }
        }
    }

    private static IEnumerable<CodeInstruction> Filter(IEnumerable<CodeInstruction> instructions)
    {
        foreach(var op in instructions)
        {
            yield return op;
            if (op.operand is not MethodInfo {Name:"Clamped"} m || m.DeclaringType!=typeof(SamplerDesc)) continue;
            yield return new(OpCodes.Ldarg_1);
            yield return new(OpCodes.Call,AccessTools.Method(typeof(IconMipmaps),nameof(Trilinear)));
        }
    }
}
