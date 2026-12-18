using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal class PreviewPose
{
    private static readonly Type Host = typeof(IMod).Assembly.GetType("Meitou.Game.GameHost", true)!;
    private static readonly FieldInfo Lengths = AccessTools.Field(Host, "AnimationLengths");
    private static readonly FieldInfo Library = AccessTools.Field(Host, "AnimationLibrary");
    private readonly Stopwatch Clock = new();
    private static readonly string[] Standing = ["idle_stand_normal", "idle_stand_relax", "idle_stand_confident", "idle_stand_guard"];
    private string[]? idles;
    private SkeletonRig? currentRig;
    internal bool Guard, Fitting;
    internal void SetRig(SkeletonRig rig)
    {
        currentRig=rig;
        idles = Standing.Where(name => rig.Clip(name) != null).ToArray();
    }

    internal void Reset()
    {
        idles = null;
        currentRig = null;
        Guard = false;
        Clock.Restart();
    }

    internal IReadOnlyList<CharacterPose> Sample(object host, CharacterSnapshot actor, out bool drawn, out bool back)
    {
        drawn = back = false;
        var look = actor.Appearance!;
        var lengths = Lengths.GetValue(host) as AnimationLengths;
        double seconds = Fitting ? 0 : Clock.Elapsed.TotalSeconds;
        var poses = new List<CharacterPose>(4);
        if (actor.Animal)
        {
            var idle=look.Body?.IdleStance;
            var clip=string.IsNullOrEmpty(idle) ? null : currentRig?.Clip(idle);
            clip ??= currentRig?.Clip("idle") ?? currentRig?.Clip("idle_stand_normal");
            if (clip is {Length:>0})
                poses.Add(new(clip.Name,(float)(seconds%clip.Length),1));
            else
                foreach(var layer in actor.Animations)
                    poses.Add(new(layer.Name,layer.Time,layer.Weight));
            return poses;
        }
        if (Guard && Library.GetValue(host) is AnimationLibrary library)
        {
            var preferred = actor.BackDrawn ? WeaponShown.BackDrawn : WeaponShown.Drawn;
            var weapon = look.Parts.FirstOrDefault(p => p.Shown == preferred)
                ?? look.Parts.FirstOrDefault(p => p.Shown is WeaponShown.Drawn or WeaponShown.BackDrawn);
            var data = weapon == null ? null : WeaponData.From(weapon.Record);
            var hand = data == null ? HandHold.Empty : HandHold.OfCategory(data.AnimationCategory);
            var stance = new AnimationStance { Combat = true, Right = hand };
            int guard = library.CombatGuard(stance, 0);
            if (guard >= 0)
            {
                List<(int Index,float Weight)> layers = [];
                if (library.Definitions[guard].Area != AnimationArea.All)
                    library.Movement(AnimationArea.Lower, 0, stance, layers);
                layers.Add((guard,1));
                foreach (var (index,weight) in layers)
                {
                    var clip = library.Definitions[index];
                    float duration = lengths?.Of(clip.Clip) ?? 0;
                    float time = clip.MoveSpeed == 0 && duration > 0 ? (float)(seconds % duration)
                        : clip.Synchs ? (clip.SynchOffset-MathF.Floor(clip.SynchOffset))*duration : 0;
                    poses.Add(new(clip.Name,time,weight));
                }
                drawn = weapon != null;
                back = weapon?.Shown == WeaponShown.BackDrawn;
            }
        }
        if (poses.Count == 0)
        {
            idles ??= Standing.Where(name => lengths?.Has(name) == true).ToArray();
            if (idles.Length == 0) idles = [look.Body?.IdleStance ?? "idle_stand_relax"];
            const double hold = 17.5, blend = 1.15;
            int i = (int)(seconds/hold % idles.Length);
            float mix = idles.Length == 1 ? 0 : (float)Math.Clamp((seconds%hold-hold+blend)/blend,0,1);
            mix = mix*mix*(3-2*mix);
            poses.Add(new(idles[i],0,1-mix));
            if (mix > 0) poses.Add(new(idles[(i+1)%idles.Length],0,mix));
        }
        // Ease back through the breathing clip instead of snapping at its loop boundary.
        const string breath = "breathing noarms";
        if (lengths?.Has(breath) == true && lengths.Of(breath) is float durationBreath && durationBreath > 0)
        {
            float sample = (float)(.5-.5*Math.Cos(seconds*.12*Math.Tau))*durationBreath;
            poses.Add(new(breath,Math.Min(sample,MathF.BitDecrement(durationBreath)),.22f));
        }
        return poses;
    }
}
