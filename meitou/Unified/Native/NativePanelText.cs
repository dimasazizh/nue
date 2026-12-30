using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Kit;
using Meitou.Modding;

namespace Nue.Unified;

internal static class NativePanelText
{
    private static readonly Vector4 Ivory = new(244/255f, 233/255f, 213/255f, 1);
    private static readonly Vector4 LightRed = new(1, 155/255f, 148/255f, 1);
    private static readonly Vector4 VanillaInk = new UiTokens().Secondary;
    private static readonly MethodInfo Secondary = AccessTools.PropertyGetter(typeof(UiTokens), nameof(UiTokens.Secondary)),
        TitleInk = AccessTools.PropertyGetter(typeof(UiTokens), nameof(UiTokens.Title)),
        GoodOnPaper = AccessTools.PropertyGetter(typeof(UiTokens), nameof(UiTokens.GoodOnPaper));
    private static readonly PropertyInfo CanvasRenderer = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Renderer");
    private static readonly Type Renderer = CanvasRenderer.PropertyType;
    private static readonly MethodInfo OutlineRect = AccessTools.Method(Renderer, "Rect");
    private static readonly PropertyInfo CanvasScale = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Scale");
    private static readonly PropertyInfo Atlas = AccessTools.Property(Renderer, "Atlas"),
        Clip = AccessTools.Property(Renderer, "CurrentClip");
    private static readonly FieldInfo Offset = AccessTools.Field(Renderer, "_offset");
    private static readonly PropertyInfo HasAtlas = AccessTools.Property(Atlas.PropertyType, "HasAtlas"),
        PaperLuminance = AccessTools.Property(Atlas.PropertyType, "PaperLuminance"),
        PaperInner = AccessTools.Property(Atlas.PropertyType, "PaperInner"),
        PaperDeckled = AccessTools.Property(Atlas.PropertyType, "PaperDeckled"),
        MessageBanner = AccessTools.Property(Atlas.PropertyType, "MessageBanner");
    private static readonly PropertyInfo RegionValid = AccessTools.Property(PaperInner.PropertyType, "Valid");
    private static readonly MethodInfo Measure = AccessTools.Method(Renderer, "MeasureText",
        [typeof(string),typeof(float),typeof(float),typeof(bool)]),
        MeasureMono = AccessTools.Method(Renderer, "MeasureMonoText"),
        MeasureBanner = AccessTools.Method(Renderer, "MeasureBannerText"),
        LineHeight = AccessTools.Method(Renderer, "LineHeight");

    private readonly record struct Surface(UiRect Bounds, bool Marked);

    private sealed class Frame
    {
        public Frame() { }
        internal bool Enabled;
        internal object? Atlas;
        internal readonly List<Surface> Surfaces = [];
        internal readonly Dictionary<ulong, Surface[]> Docks = [];
        internal ulong? RecordingDock;
        internal int DockStart;
    }

    private static readonly ConditionalWeakTable<object, Frame> Frames = new();
    [ThreadStatic] private static bool paintingSkin, paintedTexture;
    [ThreadStatic] private static bool darkAtlas;
    [ThreadStatic] private static int spanDepth;

    internal static void Install(ModContext context)
    {
        void Hook(Type type, string method, string? prefix = null, string? postfix = null,
            string? finalizer = null, string? transpiler = null, Type[]? signature = null)
        {
            HarmonyMethod? Patch(string? name) => name == null ? null : new HarmonyMethod(typeof(NativePanelText), name);
            context.Harmony.Patch(AccessTools.Method(type, method, signature), prefix: Patch(prefix),
                postfix: Patch(postfix), transpiler: Patch(transpiler), finalizer: Patch(finalizer));
        }

        // PaperInk.On is used by the Continue card, settings paper controls and
        // photo mode paper controls. The shared theme ink also serves unmodified panels.
        Hook(NativeHud.Ui("PaperInk"), "On", postfix: nameof(GeneratedPaperInk));
        Hook(NativeHud.Ui("Kit.UiThemeCatalog"), "Resolve", prefix: nameof(VanillaThemeInk));
        Hook(Renderer, "BeginFrame", postfix: nameof(BeginFrame));
        Hook(Renderer, "TryReplayOrBeginDock", postfix: nameof(BeginDock));
        Hook(Renderer, "EndDock", postfix: nameof(EndDock));
        Hook(Renderer, "InvalidateAllDocks", postfix: nameof(InvalidateDocks));

        Hook(Renderer, "Sprite", postfix: nameof(Sprite));
        Hook(Renderer, "NineSlice", postfix: nameof(NineSlice));
        Hook(Renderer, "Texture", postfix: nameof(Texture));
        Hook(Renderer, "RotatedTexture", postfix: nameof(RotatedTexture));
        Hook(Renderer, "Rect", postfix: nameof(Rect));
        Hook(Renderer, "GradientRect", postfix: nameof(GradientRect));
        Hook(Renderer, "Well", postfix: nameof(UnmarkedPanel));
        Hook(Renderer, "RustPlate", postfix: nameof(UnmarkedPanel));

        var painter = NativeHud.Ui("Hud.MeitouControlPainter");
        Hook(painter, "PaintSkin", prefix: nameof(BeginSkin), finalizer: nameof(EndSkin));
        Hook(painter, "PaintImage", prefix: nameof(BeginSkin), finalizer: nameof(EndImage));
        Hook(painter, "DrawSpan", prefix: nameof(BeginSpan), finalizer: nameof(EndSpan));
        Hook(Renderer, "DrawText", prefix: nameof(Text));
        Hook(Renderer, "DrawMonoText", prefix: nameof(MonoText));
        Hook(Renderer, "DrawBannerText", prefix: nameof(BannerText));
        Hook(NativeHud.Ui("Kit.KitCanvas"), "PaperCard", postfix: nameof(PaperCardSurface));

        foreach (var (type, method) in new[] {
            ("Hud.CommandDock", "DrawCatsClockCard"),
            ("Hud.HudBanners", "DrawNotice"),
            ("Hud.InspectorDock", "DrawHeaderCard"),
            ("Hud.MarketShopDialog", "DrawHeader"),
            ("Hud.MeitouCharacterEditor", "DrawLeftPanel"),
            ("Hud.MeitouCharacterEditor", "DrawGridPickerDialog"),
            ("Hud.MeitouContextMenu", "DrawPanel"),
            ("Hud.MeitouDialogueWindow", "DrawSpeakerHeader"),
            ("Hud.MeitouExchangeWindow", "DrawHeader"),
            ("Hud.MeitouExchangeWindow", "DrawHeaderStatus"),
            ("Hud.MeitouImportCharacterDialog", "DrawHeader"),
            ("Hud.MeitouInventoryWindows", "DrawParchmentHeader"),
            ("Hud.MeitouInventoryWindows", "DrawAlignedText"),
            ("Hud.MeitouMessageBox", "Draw"),
            ("Hud.MeitouMessageBox", "DrawButtonsRow"),
            ("Hud.MeitouMyGuiScreens", "DrawScreen"),
            ("Hud.MeitouMyGuiScreens", "DrawForgedButton"),
            ("Hud.MeitouOverviewWindow", "DrawHeader"),
            ("Hud.MeitouOverviewWindow", "DrawTabStrip"),
            ("Hud.MeitouProspectWindow", "DrawHeader"),
            ("Hud.MeitouProspectWindow", "DrawResourcesList"),
            ("Hud.MeitouShopSignPicker", "DrawCell"),
            ("Hud.MeitouStatsWindow", "DrawHeader"),
            ("Hud.ModHudHost", "DrawOpenPanels"),
            ("Hud.OverviewAiTab", "DrawTooltipCard"),
            ("Hud.OverviewFactionTab", "DrawNameCard"),
            ("Hud.OverviewSquadsTab", "DrawTopToolbar"),
            ("Hud.OverviewSquadsTab", "DrawCardHeader"),
            ("Hud.OverviewSquadsTab", "DrawName"),
            ("Hud.OverviewTechTreeTab", "DrawCategoryPill"),
            ("Hud.OverviewTechTreeTab", "DrawNodeUnlockLine"),
            ("Hud.SquadDock", "DrawSquadTabs"),
            ("Kit.KitCanvas", "PaperButton")
        }) Hook(NativeHud.Ui(type), method, transpiler: nameof(PaperCardText));
        foreach (var (type, method) in new[] {
            ("Hud.MeitouCharacterEditor", "DrawGridCell"),
            ("Hud.MeitouPanelHelpers", "DrawPaperSectionHeader"),
            ("Hud.OverviewCraftTab", "DrawDescriptionCard"),
            ("Hud.OverviewTechTreeTab", "DrawTreeNode"),
            ("Hud.OverviewTechTreeTab", "DrawDossierCard")
        }) Hook(NativeHud.Ui(type), method, transpiler: nameof(PaperTextOnly));
        Hook(NativeHud.Ui("Hud.MeitouPanelHelpers"), "PaperInkFor", postfix: nameof(ResolvedPaperInk));
        Hook(NativeHud.Ui("Hud.MeitouInventoryWindows"), "ResolveDarkerPaperInk", postfix: nameof(ResolvedPaperInk));
        Hook(NativeHud.Ui("Kit.KitCanvas"), "StepperPill", transpiler: nameof(PaperCardText),
            signature: [typeof(ulong), typeof(UiRect), typeof(string), typeof(bool), typeof(bool), typeof(string), typeof(bool)]);
        Hook(NativeHud.Ui("Hud.MeitouPauseMenu"), "DrawResumeCard", transpiler: nameof(ResumeCardText));
    }

    private static float Luminance(Vector4 ink) => .299f*ink.X + .587f*ink.Y + .114f*ink.Z;

    private static readonly MethodInfo PaperPlate = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "PaperCard");

    // Only replace PaperCard calls inside primary button renderers. HUD plates,
    // ordinary forged buttons and non-interactive paper cards keep their own skin.
    private static void OutlinePrimary(CodeInstruction op)
    {
        if (!op.Calls(PaperPlate)) return;
        op.opcode=OpCodes.Call;
        op.operand=AccessTools.Method(typeof(NativePanelText),nameof(PrimaryButtonPlate));
    }

    private static void PrimaryButtonPlate(object canvas, UiRect box, float radius, float brightness, bool shadow)
    {
        PaperPlate.Invoke(canvas,[box,radius,brightness,shadow]);
        if (CanvasRenderer.GetValue(canvas) is {} renderer)
            InnerRim(renderer,box,radius,Convert.ToSingle(CanvasScale.GetValue(canvas)),brightness);
    }

    private static void InnerRim(object renderer, UiRect box, float radius, float scale, float brightness)
    {
        // Match KitCanvas.PaperCard's inset and inner corner radius.
        float inset = Math.Max(2f, MathF.Round(3f*scale));
        if (Math.Min(box.Width, box.Height) <= 2*inset + 4) return;
        var inner = new UiRect(box.X+inset,box.Y+inset,box.Width-2*inset,box.Height-2*inset);
        float curve = Math.Max(1f,radius*scale-inset*.6f);
        var ink = Ivory with { W = brightness < .8f ? .18f : .42f + .16f*Math.Clamp((brightness-1)*10,0f,1f) };
        OutlineRect.Invoke(renderer,[inner,Vector4.Zero,curve,ink,Math.Max(1f,scale),0f]);
    }

    private static void GeneratedPaperInk(ref Vector4 __result)
    {
        if (darkAtlas || Luminance(__result) > .55f) __result = Ivory with { W = __result.W };
    }

    private static void VanillaThemeInk(ref Vector4? __3)
    {
        if (__3 is Vector4 ink && Luminance(ink) > .55f) __3 = VanillaInk;
    }

    private static void BeginFrame(object __instance)
    {
        var frame = Frames.GetOrCreateValue(__instance);
        var atlasNow = Atlas.GetValue(__instance);
        if (!ReferenceEquals(frame.Atlas, atlasNow)) frame.Docks.Clear();
        frame.Atlas = atlasNow;
        frame.Enabled = frame.Atlas is object atlas && HasAtlas.GetValue(atlas) is true &&
            PaperLuminance.GetValue(atlas) is float luminance && luminance < .35f;
        darkAtlas = frame.Enabled;
        frame.Surfaces.Clear();
        frame.RecordingDock = null;
    }

    private static void BeginDock(object __instance, ulong __0, bool __result)
    {
        var frame = Frames.GetOrCreateValue(__instance);
        if (!frame.Enabled) return;
        if (__result)
        {
            if (frame.Docks.TryGetValue(__0, out var surfaces)) frame.Surfaces.AddRange(surfaces);
            return;
        }
        frame.RecordingDock = __0;
        frame.DockStart = frame.Surfaces.Count;
    }

    private static void EndDock(object __instance)
    {
        var frame = Frames.GetOrCreateValue(__instance);
        if (frame.RecordingDock is not ulong id) return;
        frame.Docks[id] = frame.Surfaces.Skip(frame.DockStart).ToArray();
        frame.RecordingDock = null;
    }

    private static void InvalidateDocks(object __instance) => Frames.GetOrCreateValue(__instance).Docks.Clear();

    private static UiRect VisibleBounds(object renderer, UiRect bounds)
    {
        if (Clip.GetValue(renderer) is UiRect clip) bounds = bounds.Intersect(clip);
        var offset = (Vector2)Offset.GetValue(renderer)!;
        return bounds with { X = bounds.X+offset.X, Y = bounds.Y+offset.Y };
    }

    private static void Record(object renderer, UiRect bounds, bool marked)
    {
        var frame = Frames.GetOrCreateValue(renderer);
        if (!frame.Enabled) return;
        bounds = VisibleBounds(renderer, bounds);
        if (bounds.Width > 0 && bounds.Height > 0)
            frame.Surfaces.Add(new(bounds, marked));
    }

    private static void AtlasSurface(object renderer, object region, UiRect bounds, Vector4 tint)
    {
        var frame = Frames.GetOrCreateValue(renderer);
        if (!frame.Enabled || frame.Atlas is not object atlas || tint.W <= 0 ||
            RegionValid.GetValue(region) is not true) return;
        bool marked = region.Equals(PaperInner.GetValue(atlas)) ||
            region.Equals(PaperDeckled.GetValue(atlas)) || region.Equals(MessageBanner.GetValue(atlas));
        if (marked || tint.W >= .5f) Record(renderer, bounds, marked);
    }

    private static void PaperCardSurface(object __instance, UiRect __0)
    {
        if (CanvasRenderer.GetValue(__instance) is not object renderer ||
            !Frames.TryGetValue(renderer, out var frame) || !frame.Enabled ||
            frame.Atlas is not object atlas || PaperInner.GetValue(atlas) is not object region ||
            RegionValid.GetValue(region) is not true) return;
        // PaperCard insets the atlas sprite into its frame. Captions may occupy
        // the complete card, including the narrow border around the sprite.
        Record(renderer, __0, true);
    }

    private static void Sprite(object __instance, object[] __args, UiRect __1, Vector4 __2)
    {
        AtlasSurface(__instance, __args[0], __1, __2);
        NativeArtwork.PortraitSurface(__1);
    }

    private static void NineSlice(object __instance, object[] __args, UiRect __1, Vector4 __5) =>
        AtlasSurface(__instance, __args[0], __1, __5);

    private static void Texture(object __instance, UiRect __1, Vector4 __3)
    {
        if (paintingSkin)
        {
            paintedTexture |= __3.W > 0;
            return;
        }
        if (__3.W >= .5f) Record(__instance, __1, false);
    }

    private static void RotatedTexture(object __instance, UiRect __1, Vector4 __4)
    {
        if (__4.W >= .5f) Record(__instance, __1, false);
    }

    private static void Rect(object __instance, UiRect __0, Vector4 __1)
    {
        if (__1.W >= .5f) Record(__instance, __0, false);
    }

    private static void GradientRect(object __instance, UiRect __0, Vector4 __1, Vector4 __2)
    {
        if (Math.Min(__1.W, __2.W) >= .5f) Record(__instance, __0, false);
    }

    private static void UnmarkedPanel(object __instance, UiRect __0) => Record(__instance, __0, false);

    private static bool MarkedSkin(string? skin) => skin is
        "Kenshi_OrdersTextboxSkin" or "Kenshi_SpeedTextboxSkin" or
        "Kenshi_TimeMoneyPanelSkin" or "Kenshi_FloatinglPanelSmallSkin" or "Kenshi_MessageSkin" or
        "Kenshi_GenericTextBoxSkin" or "Kenshi_GenericTextBoxBorderlessSkin" or
        "Kenshi_GenericTextBoxFlatSkin" or "Kenshi_GenericTextBoxFlatSmallSkin" or
        "Kenshi_GenericTextBox" or "Kenshi_GenericTextBoxFlat" or "Kenshi_GenericTextBoxFlatSmall";

    private static void BeginSkin(out (bool Painting, bool Painted) __state)
    {
        __state = (paintingSkin, paintedTexture);
        paintingSkin = true;
        paintedTexture = false;
    }

    private static void EndSkin(object __0, UiControl __3, UiRect __4,
        (bool Painting, bool Painted) __state, Exception? __exception)
    {
        bool drawn = paintedTexture;
        (paintingSkin, paintedTexture) = __state;
        if (!drawn || __exception != null || CanvasRenderer.GetValue(__0) is not object renderer) return;
        string? skin = __3.Skin;
        if (MarkedSkin(skin)) Record(renderer, __4, true);
        else if (!string.IsNullOrEmpty(skin) && !skin.Contains("TextBoxEmpty", StringComparison.OrdinalIgnoreCase) &&
            !skin.Contains("EditBoxEmpty", StringComparison.OrdinalIgnoreCase))
            Record(renderer, __4, false);
    }

    private static void EndImage(object __0, UiControl __3, UiRect __4,
        (bool Painting, bool Painted) __state, Exception? __exception)
    {
        bool drawn = paintedTexture;
        (paintingSkin, paintedTexture) = __state;
        if (__exception != null || CanvasRenderer.GetValue(__0) is not object renderer) return;
        __3.Properties.TryGetValue("ImageTexture", out var texture);
        bool marked = texture is "meitou:menu:card:v6" or "meitou:menu:card-hover:v6" or
            "meitou:settings:v6:paper" or "meitou:settings:v6:paper-hover";
        if (drawn) Record(renderer, __4, marked);
        // Settings draws Resume/Save as a textured surface, including a separate hover layer.
        if (__3.Name=="settings-surface" && texture is "meitou:settings:v6:paper" or "meitou:settings:v6:paper-hover")
        {
            if (!float.TryParse(__3.Properties.GetValueOrDefault("ImageBorderScale"),
                System.Globalization.CultureInfo.InvariantCulture,out float scale) || scale<=0) scale=1;
            InnerRim(renderer,__4,4f,scale,texture.EndsWith("-hover",StringComparison.Ordinal)?1.1f:1f);
        }
    }

    private static bool Contains(UiRect outer, UiRect inner) => inner.X >= outer.X && inner.Y >= outer.Y &&
        inner.X+inner.Width <= outer.X+outer.Width && inner.Y+inner.Height <= outer.Y+outer.Height;

    private static bool OnMarkedSurface(Frame frame, UiRect bounds)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0) return false;
        // Walk the actual draw order: a later, unrelated panel covers the earlier paper.
        for (int i = frame.Surfaces.Count-1; i >= 0; i--)
        {
            var surface = frame.Surfaces[i];
            var overlap = surface.Bounds.Intersect(bounds);
            if (overlap.Width <= 0 || overlap.Height <= 0) continue;
            return surface.Marked && Contains(surface.Bounds, bounds);
        }
        return false;
    }

    private static void Brighten(object renderer, UiRect bounds, ref Vector4 colour)
    {
        if (colour.W <= 0 || Luminance(colour) >= .7f ||
            !Frames.TryGetValue(renderer, out var frame) || !frame.Enabled ||
            !OnMarkedSurface(frame, VisibleBounds(renderer, bounds))) return;
        colour = PaperContrast(colour);
    }

    private static Vector4 PaperContrast(Vector4 colour)
    {
        BrightenWarning(ref colour);
        float brightness = Luminance(colour);
        if (colour.W <= 0 || brightness >= .7f) return colour;
        float mix = (.7f-brightness)/(Luminance(Ivory)-brightness);
        return Vector4.Lerp(colour, Ivory with { W = colour.W }, mix);
    }

    private static void BrightenWarning(ref Vector4 colour)
    {
        // Leave neutral ink and the original brown and gold text alone.
        if (colour.W > 0 && Luminance(colour) < .68f && colour.X-colour.Y >= .17f &&
            colour.X >= 1.6f*colour.Y && colour.X >= 1.6f*colour.Z)
            colour = LightRed with { W = colour.W };
    }

    private static void TextBounds(object renderer, string text, float x, float y, float size,
        float spacing, bool uppercase, bool mono, ref Vector4 colour)
    {
        BrightenWarning(ref colour);
        if (string.IsNullOrEmpty(text) || colour.W <= 0 || Luminance(colour) >= .7f ||
            !Frames.TryGetValue(renderer, out var frame) || !frame.Enabled ||
            !OnMarkedSurface(frame, VisibleBounds(renderer, new UiRect(x, y, 1, 1)))) return;
        float width = (float)(mono ? MeasureMono.Invoke(renderer, [text, size]) :
            Measure.Invoke(renderer, [text, size, spacing, uppercase]))!;
        float height = (float)LineHeight.Invoke(renderer, [size])!;
        Brighten(renderer, new(x, y, width, height), ref colour);
    }

    private static void Text(object __instance, string __0, float __1, float __2, float __3,
        ref Vector4 __4, float __5, bool __6)
    {
        if (spanDepth == 0) TextBounds(__instance, __0, __1, __2, __3, __5, __6, false, ref __4);
        if (NativeArtwork.InspectorInk && __4.W>.9f && __4.X<.36f && __4.Y<.3f && __4.Z<.25f)
            __4=NativeArtwork.Phosphor with {W=__4.W};
        else if (NativeArtwork.InstrumentText && __4.X>.48f && __4.Y>.43f &&
            MathF.Abs(__4.X-__4.Y)<.14f && __4.Z>.34f && __4.Z<=__4.X+.08f)
            __4=NativeArtwork.InstrumentInk(__0,__6) with {W=__4.W};
    }

    private static void MonoText(object __instance, string __0, float __1, float __2, float __3, ref Vector4 __4) =>
        TextBounds(__instance, __0, __1, __2, __3, 0, false, true, ref __4);

    private static void BannerText(object __instance, string __0, UiRect __1, float __2,
        ref Vector4 __3, float __4, bool __6)
    {
        BrightenWarning(ref __3);
        if (string.IsNullOrEmpty(__0) || __3.W <= 0 || Luminance(__3) >= .7f ||
            !Frames.TryGetValue(__instance, out var frame) || !frame.Enabled) return;
        float width = Math.Min(__1.Width, (float)MeasureBanner.Invoke(__instance, [__0, __2, __4, __6])!);
        float height = Math.Min(__1.Height, __2);
        Brighten(__instance, new(__1.X+(__1.Width-width)/2, __1.Y+(__1.Height-height)/2,
            width, height), ref __3);
    }

    private static void BeginSpan(object __0, string __1, float __2, float __3, float __4, ref Vector4 __5)
    {
        spanDepth++;
        TextBounds(__0, __1, __2, __3, __4, 0, false, false, ref __5);
    }

    private static void EndSpan() => spanDepth--;

    private static IEnumerable<CodeInstruction> PaperCardText(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        bool primary = original.Name is "PaperButton" or "DrawButtonsRow" or "DrawForgedButton";
        foreach (var op in instructions)
        {
            if (primary) OutlinePrimary(op);
            RewritePaperGetter(op);
            yield return op;
        }
    }

    private static void RewritePaperGetter(CodeInstruction op)
    {
        string? replacement = op.Calls(Secondary) ? nameof(PaperSecondary) :
            op.Calls(TitleInk) ? nameof(PaperTitle) :
            op.Calls(GoodOnPaper) ? nameof(PaperGood) : null;
        if (replacement == null) return;
        op.opcode = OpCodes.Call;
        op.operand = AccessTools.Method(typeof(NativePanelText), replacement);
    }

    private static IEnumerable<CodeInstruction> PaperTextOnly(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        for (int i = 0; i < code.Count; i++)
        {
            if (!code[i].Calls(Secondary) && !code[i].Calls(TitleInk) && !code[i].Calls(GoodOnPaper)) continue;
            // These cards reuse paper ink for their rules, borders and icon wells.
            // Only replace getters that feed a text draw, leaving those surfaces alone.
            for (int j = i+1; j < code.Count; j++)
            {
                if (code[j].operand is not MethodInfo method) continue;
                if (method.Name is "DrawText" or "DrawCenteredText" or "DrawRightText" or
                    "DrawDossierRow" or "DrawWrappedText" or "DrawLabelValue")
                {
                    RewritePaperGetter(code[i]);
                    break;
                }
                if (method.Name is "Rect" or "Texture" or "Sprite" or "NineSlice" or "Plate" or
                    "PaperCard" or "Well" or "Line" or "DrawPaperSectionHeader") break;
            }
        }
        return code;
    }

    private static void ResolvedPaperInk(ref Vector4 __result)
    {
        if (darkAtlas) __result = PaperContrast(__result);
    }

    private static IEnumerable<CodeInstruction> ResumeCardText(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        foreach (var op in code) OutlinePrimary(op);
        for (int i = 0; i+1 < code.Count; i++)
        {
            // The two stored colours belong to the ESC badge background and border.
            if (!code[i].Calls(Secondary) || code[i+1].IsStloc()) continue;
            code[i].opcode = OpCodes.Call;
            code[i].operand = AccessTools.Method(typeof(NativePanelText), nameof(PaperSecondary));
        }
        return code;
    }

    private static Vector4 PaperSecondary(UiTokens tokens) => darkAtlas
        ? Ivory with { W = tokens.Secondary.W } : tokens.Secondary;

    private static Vector4 PaperTitle(UiTokens tokens) => darkAtlas
        ? PaperContrast(tokens.Title) : tokens.Title;

    private static Vector4 PaperGood(UiTokens tokens) => darkAtlas
        ? PaperContrast(tokens.Good with { W = tokens.GoodOnPaper.W }) : tokens.GoodOnPaper;
}
