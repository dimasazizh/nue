using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;

namespace Nue.Unified;

// Both renderer methods gained a trailing optional grayscale value in 0.51.
// Reflection requires an argument even when the caller wants the default.
internal sealed class TextureDraw
{
    private readonly MethodInfo method;
    private readonly bool grayscale;

    internal TextureDraw(Type renderer, string name)
    {
        var texture = typeof(Meitou.Game.Rendering.Gpu.SampledTexture);
        Type[] signature = name == "RotatedTexture"
            ? [texture, typeof(UiRect), typeof(Vector4), typeof(float), typeof(Vector4), typeof(bool)]
            : [texture, typeof(UiRect), typeof(Vector4), typeof(Vector4), typeof(float), typeof(bool),
               typeof(Vector4?), typeof(float), typeof(float), typeof(float), typeof(float)];
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.ExactBinding;
        var extended = renderer.GetMethod(name, flags, null, [.. signature, typeof(float)], null);
        grayscale = extended != null;
        method = extended ?? renderer.GetMethod(name, flags, null, signature, null)
            ?? throw new MissingMethodException(renderer.FullName, name);
        if (method.ReturnType != typeof(void)) throw new MissingMethodException(renderer.FullName, name);
    }

    internal void Invoke(object? renderer, object?[] args) =>
        method.Invoke(renderer, grayscale ? [.. args, 0f] : args);
}

internal static partial class NativeArtwork
{
    private static readonly PropertyInfo Renderer = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Renderer");
    private static readonly TextureDraw Texture = new(Renderer.PropertyType, "Texture");
    private static readonly MethodInfo Line = AccessTools.Method(Renderer.PropertyType, "Line");
    private static readonly MethodInfo Text = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "DrawCenteredText");
    private static readonly PropertyInfo Textures = AccessTools.Property(typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface"), "UiTextures");
    private static readonly MethodInfo Sample = AccessTools.Method(Textures.PropertyType, "TryGetTextureSampled");

    private static readonly MethodInfo Rect = AccessTools.Method(Renderer.PropertyType, "Rect");
    private static readonly string[] Commands = ["block","hold","passive","jobs","ranged","taunt","sneak","rescue","medic","prospect"];
    private static readonly string[] Icons = new string[Commands.Length];
    private static string folder = "";
    private static object? store;
    internal static void SetPlayer(object player) => store = Textures.GetValue(player);

    private static string sands="";
    internal static bool Icon(object canvas,object player,UiRect rect,string asset,float opacity)
    {
        if (Sample.Invoke(Textures.GetValue(player),["file:"+Path.Combine(folder,asset)])
            is not System.Runtime.CompilerServices.ITuple image || image[0]==null) return false;
        Texture.Invoke(Renderer.GetValue(canvas),[image[0],rect,new Vector4(0,0,1,1),
            new Vector4(1,1,1,opacity),0f,false,null,0f,0f,0f,0f]);
        return true;
    }

    internal static void Sands(object canvas,object player,UiRect viewport,float opacity=.30f)
    {
        if (viewport.Width<=0 || viewport.Height<=0 ||
            Sample.Invoke(Textures.GetValue(player),[sands]) is not System.Runtime.CompilerServices.ITuple image ||
            image[1] is not int w || image[2] is not int h || w<=0 || h<=0) return;
        float cover=Math.Max(viewport.Width/w,viewport.Height/h);
        float u=(1-viewport.Width/(w*cover))/2, v=(1-viewport.Height/(h*cover))/2;
        Texture.Invoke(Renderer.GetValue(canvas),[image[0],viewport,new Vector4(u,v,1-u,1-v),
            new Vector4(1,1,1,opacity),0f,false,null,0f,0f,0f,0f]);
    }

    private static string gearSheet="", lightGearSheet="";
    private static readonly int[] GearColumns=[375,893,1411,1929];
    private static readonly int[] GearRows=[336,860,1383];

    // Sample only the artwork above each caption on the 2304 x 1728 reference sheet.
    private static void EmptyGear(object canvas,UiControl c,bool __3)
    {
        if (store==null || !c.Properties.ContainsKey("NueEmptyGear")) return;
        int index=c.Name switch
        {
            "back" or "back_2" or "hip"=>0,
            "shirt"=>1, "gloves"=>2, "belt" or "eyes_belts"=>3,
            "backpack_attach"=>4, "eyes_hats"=>5, "head"=>6, "eyes_eyes"=>7,
            "neck" or "lw_neck"=>8, "armour"=>9, "legs"=>10, "boots"=>11,
            _=>-1
        };
        bool darkSlots=__3;
        if (index<0 || Sample.Invoke(store,[darkSlots?gearSheet:lightGearSheet]) is not System.Runtime.CompilerServices.ITuple sample) return;
        int x=GearColumns[index%4], y=GearRows[index/4];
        var uv=new Vector4((x-168)/2304f,(y-168)/1728f,(x+168)/2304f,(y+168)/1728f);
        var r=c.Bounds;
        if (c.Properties.ContainsKey("NueTrade"))
        {
            float inset=16*TradeLayout.S;
            r=r with {Y=r.Y+inset,Height=r.Height-inset};
        }
        float glow=NativeInventory.EmptySlotHover;
        float side=Math.Min(r.Width,r.Height)*(.88f+.08f*glow);
        var icon=new UiRect(r.X+(r.Width-side)/2,r.Y+(r.Height-side)/2,side,side);
        Texture.Invoke(Renderer.GetValue(canvas),[sample[0],icon,uv,Vector4.One,0f,false,null,0f,0f,0f,0f]);
        if (glow>0)
            Texture.Invoke(Renderer.GetValue(canvas),[sample[0],icon,uv,new Vector4(1,1,1,.6f*glow),0f,false,null,0f,0f,0f,0f]);
    }

    internal static bool HasIcon(int i) => store != null && Sample.Invoke(store, [Icons[i]]) != null;

    internal static void Order(object canvas, int index, UiRect r, bool active, bool hovered)
    {
        var prefs = Preferences.Current;
        int? colour = active ? prefs.ActiveRgb : prefs.InactiveRgb;
        if (hovered) colour = prefs.HoverRgb ?? colour;
        if (colour is int rgb)
        {
            var tint = new Vector4((rgb >> 16 & 255)/255f, (rgb >> 8 & 255)/255f, (rgb & 255)/255f, .24f);
            Rect.Invoke(Renderer.GetValue(canvas), [r, tint, 2f, null, 1f, 0f]);
        }
        if (!prefs.Icons || store == null || Sample.Invoke(store, [Icons[index]]) is not System.Runtime.CompilerServices.ITuple sample) return;
        float side = Math.Min(r.Width, r.Height)*.88f;
        var icon = new UiRect(r.X+(r.Width-side)/2, r.Y+(r.Height-side)/2, side, side);
        Texture.Invoke(Renderer.GetValue(canvas), [sample[0], icon, new Vector4(0,0,1,1), Vector4.One, 0f, false, null, 0f, 0f, 0f, 0f]);
    }

    internal static void Install(ModContext context)
    {
        folder = Path.Combine(context.Folder, "artwork");
        sands="file:"+Path.Combine(folder,"Sands.jpeg");
        gearSheet="file:"+Path.Combine(folder,"nue_gear_slots.png");
        lightGearSheet="file:"+Path.Combine(folder,"nue_gear_slots_light.png");
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Hud.MeitouInventoryWindows"),"DrawInventorySlot"),
            postfix:new HarmonyMethod(typeof(NativeArtwork),nameof(EmptyGear)));
        for (int i = 0; i < Commands.Length; i++)
            Icons[i] = "file:" + Path.Combine(folder, $"nue_icon_{Commands[i]}.png");
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("Hud.MeitouBuildWindow"), "DrawCategoriesRail"),
            transpiler: new HarmonyMethod(typeof(NativeArtwork), nameof(CategoryIcons)));
    }

    private static IEnumerable<CodeInstruction> CategoryIcons(IEnumerable<CodeInstruction> instructions,
        MethodBase __originalMethod)
    {
        var locals = __originalMethod.GetMethodBody()!.LocalVariables;
        var code = instructions.ToList();
        int at = code.FindIndex(op => op.operand is MethodInfo { Name: "ShownCategory" });
        if (at < 0 || locals.Count < 17 || locals[14].LocalType != typeof(string) ||
            locals[15].LocalType != typeof(bool) || locals[16].LocalType != typeof(UiRect)) return code;
        // Keep native input, clipping and scroll. Reserve the icon gutter in text fitting and drawing.
        foreach (var op in code.Skip(at))
        {
            if (op.opcode == OpCodes.Ldc_R4 && op.operand is 12f) op.operand = 29f;
            else if (op.opcode == OpCodes.Ldc_R4 && op.operand is 8f) op.operand = 25f;
        }
        code.InsertRange(at + 1, new CodeInstruction[]
        {
            new(OpCodes.Ldarg_1), new(OpCodes.Ldarg_2),
            CodeInstruction.LoadLocal(14), CodeInstruction.LoadLocal(15), CodeInstruction.LoadLocal(16),
            new(OpCodes.Call, AccessTools.Method(typeof(NativeArtwork), nameof(DrawCategoryIcon),
                [typeof(object), typeof(object), typeof(string), typeof(bool), typeof(UiRect)]))
        });
        return code;
    }

    private static void DrawCategoryIcon(object canvas, object player, string category, bool selected, UiRect row)
    {
        var textures = Textures.GetValue(player);
        if (textures == null) return;
        string asset = selected ? "nue_build_menu_icons_selected.png" : "nue_build_menu_icons.png";
        if (Sample.Invoke(textures, ["file:" + Path.Combine(folder, asset)]) is not System.Runtime.CompilerServices.ITuple sample) return;
        int cell = (int)CategorySymbol(category);
        int[] source = [cell%5*64, cell/5*64, 64, 64];
        float w = (int)sample[1]!, h = (int)sample[2]!;
        var uv = new Vector4(source[0]/w, source[1]/h, (source[0]+source[2])/w, (source[1]+source[3])/h);
        float size = row.Height * .9f;
        var icon = new UiRect(row.X + size*.2f, row.Y + size*.05f, size, size);
        Texture.Invoke(Renderer.GetValue(canvas), [sample[0], icon, uv, Vector4.One, 0f, false, null, 0f, 0f, 0f, 0f]);
    }

    private enum Symbol
    {
        House, Tent, Hammer, Shield, Sprout, Food, Chair, Lantern, Pickaxe, Power,
        Crate, Bench, Loom, Forge, Bed, Door, Turret, Water, Research, Road
    }

    private static Symbol CategorySymbol(string name) => name.Trim().ToLowerInvariant() switch
    {
        "camping" => Symbol.Tent,
        "crafting" or "industry" => Symbol.Hammer,
        "defence" or "defense" or "walls" => Symbol.Shield,
        "farming" => Symbol.Sprout,
        "food" or "cooking" => Symbol.Food,
        "interior" or "furniture" => Symbol.Chair,
        "lights" or "lighting" => Symbol.Lantern,
        "mining" => Symbol.Pickaxe,
        "power" => Symbol.Power,
        "storage" => Symbol.Crate,
        "research" or "tech" => Symbol.Research,
        "water" => Symbol.Water,
        "roads" => Symbol.Road,
        _ => Symbol.House
    };

    internal static void Compass(object player, object canvas, UiRect r, float s)
    {
        if (NativeSubject.Session(player) is not {} session) return;
        float yaw = session.CameraAt().Yaw;
        string[] labels = ["N","NE","E","SE","S","SW","W","NW"];
        var renderer = Renderer.GetValue(canvas);
        var ink = Fallout ? Phosphor : new Vector4(.93f,.77f,.49f,1);
        float mid = r.X + r.Width/2;
        for (int i = 0; i < 48; i++)
        {
            float offset = MathF.IEEERemainder(i*MathF.Tau/48 + yaw, MathF.Tau);
            float x = mid + offset * (r.Width-32*s) / (2*MathF.PI/3);
            if (MathF.Abs(offset) > MathF.PI/3) continue;
            if (i%6 == 0)
                Text.Invoke(canvas, [labels[i/6], new UiRect(x-16*s,r.Y,32*s,24*s), 12*s, ink, 0f, false]);
            else Line.Invoke(renderer, [new Vector2(x,r.Y+12*s),new Vector2(x,r.Y+17*s),s,ink]);
        }
        Line.Invoke(renderer, [new Vector2(mid,r.Y+22*s),new Vector2(mid,r.Y+32*s),2*s,ink]);
    }
}
