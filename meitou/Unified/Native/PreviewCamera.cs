using System.Numerics;
using HarmonyLib;
using Meitou.Simulation;
using Meitou.Data.Characters;
using Meitou.Game.Rendering.Characters;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private readonly Vector2?[] anchors=new Vector2?[4];
    internal static Vector2 LimbCentre(CharacterId owner,int index)
    {
        var panel=extraViews.FirstOrDefault(p=>p.subject?.Id==owner) ?? (partner.lastOwner==owner ? partner : primary);
        bool arm=index<2;
        float sign=index%2==0 ? 1 : -1;
        var point=panel.anchors[index] ?? new Vector2(114+sign*(arm?54:25),arm?116:239);
        // Keep the left/right drop areas disjoint even on narrow or asymmetric rigs.
        return new Vector2(114+sign*Math.Clamp(sign*(point.X-114),25,88),
            arm ? Math.Clamp(point.Y,60,134) : Math.Clamp(point.Y,240,286));
    }

    private static readonly string[] FrameBones = ["Bip01 Head","Bip01 Neck","Bip01 Pelvis",
        "Bip01 L Hand","Bip01 R Hand","Bip01 L UpperArm","Bip01 R UpperArm",
        "Bip01 L Calf","Bip01 R Calf","Bip01 L Foot","Bip01 R Foot","Bip01 L Toe0","Bip01 R Toe0"];
    private SkeletonRig? poseRig;
    private Vector3[]? framePoints;
    private object? framedAsset;
    private long framedKey;
    private bool framedGuard;
    private float framePadding, eyeHeight;
    private static class StageFields
    {
        internal static readonly System.Reflection.MethodInfo Index = AccessTools.Method(Render, "StageLiveIndex",[typeof(long)])
            ?? AccessTools.Method(Render, "LiveIndex",[typeof(long)]);
        internal static readonly System.Reflection.FieldInfo Instances = AccessTools.Field(Render, "_live");
        private static readonly Type Live = Instances.FieldType.GetElementType()!;
        internal static readonly System.Reflection.FieldInfo World = AccessTools.Field(Live, "World"),
            Asset = AccessTools.Field(Live, "Asset"), State = AccessTools.Field(Live, "State"),
            Rig = AccessTools.Field(Asset.FieldType, "Rig"), Bones = AccessTools.Field(State.FieldType, "Bones");
    }

    // Only the mod's transparent inventory stage gets this camera. Freeze the measured
    // pose envelope across animation ticks so breathing cannot move the camera.
    private static void FrameAvatar(object __instance, in EditorStageRequest r, ref (Vector3 Eye, Vector3 Pivot) __result)
    {
        primary.Frame(__instance,r,ref __result);
        craftPanel.Frame(__instance,r,ref __result);
        partner.Frame(__instance,r,ref __result);
        foreach(var panel in extraViews) panel.Frame(__instance,r,ref __result);
    }

    private void Frame(object __instance, EditorStageRequest r, ref (Vector3 Eye, Vector3 Pivot) __result)
    {
        if (request != r || !ReferenceEquals(renderer,__instance)) return;
        int index = (int)StageFields.Index.Invoke(__instance,[r.Key])!;
        if (index < 0) return;
        var live = ((Array)StageFields.Instances.GetValue(__instance)!).GetValue(index)!;
        var world = (Matrix4x4)StageFields.World.GetValue(live)!;
        var asset = StageFields.Asset.GetValue(live)!;
        var rig = (SkeletonRig)StageFields.Rig.GetValue(asset)!;
        if (!ReferenceEquals(poseRig, rig))
        {
            poseRig = rig;
            poseState.SetRig(rig);
        }
        var state = StageFields.State.GetValue(live);
        if (state is null || StageFields.Bones.GetValue(state) is not Matrix4x4[] bones) return;
        if (framePoints == null || framedKey != r.Key || framedGuard != poseState.Guard || !ReferenceEquals(asset,framedAsset))
        {
            var points = new List<Vector3>();
            if (subject?.Animal==true)
            {
                // Animal rigs have species-specific bone names and proportions.
                for(int i=0;i<Math.Min(rig.BoneCount,bones.Length);i++)
                {
                    var point=Vector3.TransformNormal(Vector3.Transform(rig.BindPosition[i],bones[i]),world);
                    if (float.IsFinite(point.LengthSquared())) points.Add(point);
                }
                if (points.Count<2) return;
                var span=points.Aggregate(Vector3.Max)-points.Aggregate(Vector3.Min);
                if (span.LengthSquared()<1) return;
                framePadding=span.Length()*.11f;
                eyeHeight=points.Max(p=>p.Y);
            }
            else
            {
                // Crop the crafting stage to the worn region. Keep both feet in
                // view for footwear and focus on one hand for matching gloves.
                string[] joints=this!=craftPanel ? FrameBones : wornSlot switch
                {
                    AttachSlot.Hat or AttachSlot.Eyes => ["Head","Neck"],
                    AttachSlot.Neck => ["Neck","L UpperArm","R UpperArm"],
                    AttachSlot.Belt => ["Pelvis"],
                    AttachSlot.Gloves => ["R Hand"],
                    AttachSlot.Boots => ["L Foot","R Foot","L Toe0","R Toe0"],
                    AttachSlot.Legs => ["Pelvis","L Calf","R Calf","L Foot","R Foot"],
                    _ => ["Neck","L UpperArm","R UpperArm","Pelvis"]
                };
                foreach (var joint in joints)
                {
                    string name=this==craftPanel ? "Bip01 "+joint : joint;
                    if (rig.Handle(name) is int h && (uint)h < (uint)bones.Length)
                        points.Add(Vector3.TransformNormal(Vector3.Transform(rig.BindPosition[h],bones[h]),world));
                }
                if (this==craftPanel ? points.Count==0 :
                    points.Count < 3 || Vector3.DistanceSquared(points[0],points[^1]) < 1) return;
                float stature = Math.Max(1, (rig.HeadBone >= 0 ? rig.BindPosition[rig.HeadBone].Length() : 20)
                    * Vector3.TransformNormal(Vector3.UnitY,world).Length());
                framePadding = stature * .055f;
                // The head joint is inside the skull. Extend the posed neck-to-head axis to frame the crown.
                eyeHeight = points.Max(p => p.Y);
                if (this==craftPanel)
                {
                    float offset=wornSlot switch
                    {
                        AttachSlot.Hat => .045f,
                        AttachSlot.Eyes => .055f,
                        AttachSlot.Boots => .055f,
                        AttachSlot.Belt => .025f,
                        _ => 0
                    };
                    for(int i=0;i<points.Count;i++) points[i]+=Vector3.UnitY*(stature*offset);
                    framePadding=stature*(wornSlot switch
                    {
                        AttachSlot.Hat => .17f,
                        AttachSlot.Boots => .18f,
                        AttachSlot.Belt => .23f,
                        AttachSlot.Gloves => .19f,
                        AttachSlot.Legs => .09f,
                        _ => .12f
                    });
                    eyeHeight=points.Average(p=>p.Y)+stature*.035f;
                }
                else if (rig.Handle("Bip01 Head") is int head && head < bones.Length &&
                    rig.Handle("Bip01 Neck") is int neck && neck < bones.Length)
                {
                    var headPoint = Vector3.TransformNormal(Vector3.Transform(rig.BindPosition[head], bones[head]), world);
                    var neckPoint = Vector3.TransformNormal(Vector3.Transform(rig.BindPosition[neck], bones[neck]), world);
                    var neckToHead = headPoint - neckPoint;
                    var crown = neckToHead.LengthSquared() > 1e-4f ? Vector3.Normalize(neckToHead) : Vector3.UnitY;
                    points.Add(headPoint + crown * (stature * .12f));
                    eyeHeight = headPoint.Y + neckToHead.Y * .35f;
                }
            }
            framePoints = points.ToArray();
            framedGuard = poseState.Guard;
            framedKey = r.Key;
            framedAsset = asset;
        }
        var orbit = __result.Eye - __result.Pivot;
        var forward = Vector3.Normalize(new Vector3(orbit.X,0,orbit.Z));
        var right = Vector3.Cross(Vector3.UnitY, forward);
        var frame = framePoints;
        var lo = frame.Aggregate(Vector3.Min);
        var hi = frame.Aggregate(Vector3.Max);
        var centre = (lo + hi) / 2;
        float tanY = MathF.Tan(r.FieldOfView/2), tanX = tanY*r.Width/r.Height;
        float levelDistance = Math.Max(1, FitDistance(forward, .87f));
        float tilt = Math.Clamp(MathF.Atan2(eyeHeight - centre.Y, levelDistance), -.5f, .5f);
        var direction = forward * MathF.Cos(tilt) + Vector3.UnitY * MathF.Sin(tilt);
        bool idle = this!=craftPanel && !poseState.Guard;
        if (idle)
        {
            // Raise the camera's aim along the screen's vertical axis so the avatar sits lower.
            var cameraUp = Vector3.Cross(direction, right);
            centre += cameraUp * ((hi.Y - lo.Y) * .065f);
        }
        // Fit with the actual camera angle. Keep clearance even at the closest zoom.
        float distance = Math.Max(FitDistance(direction, 1.6f),
            FitDistance(direction, idle ? .96f : .87f) * zoom);
        var pivot = world.Translation + centre;
        __result = (pivot + direction * distance, pivot);

        if (limbMode)
        {
            var up=Vector3.Cross(direction,right);
            // Project the middle of each posed arm and shin through the same camera
            // as the preview. Missing bones use the neutral layout in LimbCentre.
            for(int i=0;i<4;i++)
            {
                string side=i%2==0 ? "Bip01 L " : "Bip01 R ";
                if (rig.Handle(side+(i<2?"UpperArm":"Calf")) is not int a ||
                    rig.Handle(side+(i<2?"Hand":"Foot")) is not int b ||
                    (uint)a>=bones.Length || (uint)b>=bones.Length) continue;
                Vector3 Bone(int h)=>Vector3.TransformNormal(Vector3.Transform(rig.BindPosition[h],bones[h]),world);
                var delta=(Bone(a)+Bone(b))*.5f-centre;
                float z=distance-Vector3.Dot(delta,direction);
                if (z<=0) continue;
                float nx=Vector3.Dot(delta,right)/(z*tanX), ny=Vector3.Dot(delta,up)/(z*tanY);
                if (float.IsFinite(nx) && float.IsFinite(ny)) anchors[i]=new Vector2(114*(1+nx),170*(1-ny));
            }
        }

        float FitDistance(Vector3 viewDirection, float frameFraction)
        {
            var up = Vector3.Cross(viewDirection, right);
            float padding = framePadding * (!poseState.Guard ? .68f : 1);
            float fit = 0;
            foreach (var point in frame)
            {
                var delta = point - centre;
                float horizontal = (Math.Abs(Vector3.Dot(delta, right)) + padding) / (tanX * frameFraction);
                float vertical = (Math.Abs(Vector3.Dot(delta, up)) + padding) / (tanY * frameFraction);
                fit = Math.Max(fit, Vector3.Dot(delta, viewDirection) + Math.Max(horizontal, vertical));
            }
            return fit;
        }
    }

}
