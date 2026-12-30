using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;

namespace Nue.Unified;

internal static partial class WorldMapRegions
{
    private static readonly PropertyInfo Renderer = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Renderer");
    private static readonly MethodInfo PushClip=AccessTools.Method(Renderer.PropertyType,"PushClip");
    private static readonly MethodInfo PopClip=AccessTools.Method(Renderer.PropertyType,"PopClip");
    private static readonly MethodInfo Banner=AccessTools.Method(Renderer.PropertyType,"DrawBannerText");
    private static readonly MethodInfo Measure=AccessTools.Method(Renderer.PropertyType,"MeasureBannerText");
    private static readonly MethodInfo Flush=AccessTools.Method(Renderer.PropertyType,"FlushDeferredGlyphs");
    private static readonly FieldInfo Glyphs=AccessTools.Field(Renderer.PropertyType,"_glyphVertices");
    private static readonly FieldInfo GlyphCount=AccessTools.Field(Renderer.PropertyType,"_glyphFloatCount");
    private static readonly FieldInfo Offset=AccessTools.Field(Renderer.PropertyType,"_offset");

    private sealed record MapLabel(string[] Lines,Vector2 Centre,float Size,float Width,float Angle);

    // Find interior anchors once per territory change. A distance from the
    // perimeter is more useful than a centroid on islands and crescent shapes.
    private static List<MapLabel> LayoutLabels(OverlayState state,Func<string,float,float,bool,float> measure)
    {
        var ids=state.DisplayCells;
        var depth=new int[ids.Length];
        var queue=new Queue<int>();
        for (int i=0;i<ids.Length;i++)
        {
            int id=ids[i];
            if (id<0) continue;
            if (i<Cells || i>=ids.Length-Cells || i%Cells==0 || i%Cells==Cells-1 ||
                ids[i-1]!=id || ids[i+1]!=id || ids[i-Cells]!=id || ids[i+Cells]!=id)
            {
                depth[i]=1;
                queue.Enqueue(i);
            }
        }
        int[] offsets=[-1,1,-Cells,Cells];
        while (queue.TryDequeue(out int cell))
            foreach (int delta in offsets)
            {
                int n=cell+delta;
                if ((uint)n>=ids.Length || ids[n]!=ids[cell] || depth[n]!=0) continue;
                depth[n]=depth[cell]+1;
                queue.Enqueue(n);
            }

        // Match the two triangles in each mesh cell: the NW-SE diagonal
        // connects, but two regions touching only across NE-SW do not.
        var component=new int[ids.Length];
        var labels=new List<MapLabel>();
        var members=new List<int>();
        for (int seed=0;seed<ids.Length;seed++)
        {
            if (ids[seed]<0 || component[seed]!=0) continue;
            int part=seed+1;
            members.Clear();
            void Visit(int index)
            {
                if (component[index]!=0 || ids[index]!=ids[seed]) return;
                component[index]=part;
                members.Add(index);
            }
            Visit(seed);
            for (int k=0;k<members.Count;k++)
            {
                int i=members[k];
                bool left=i%Cells!=0,right=i%Cells!=Cells-1;
                if (left) Visit(i-1);
                if (right) Visit(i+1);
                if (i>=Cells)
                {
                    Visit(i-Cells);
                    if (left) Visit(i-Cells-1);
                }
                if (i<ids.Length-Cells)
                {
                    Visit(i+Cells);
                    if (right) Visit(i+Cells+1);
                }
            }
            string text=state.Entries[ids[seed]].Label.Trim();
            if (text.Length==0) continue;
            // The deepest cell centre always admits a small box, even if
            // the group's centroid sits on a boundary or inside a bay.
            int deepest=members.MaxBy(i=>depth[i]);
            var anchors=new List<Vector2> { new(deepest%Cells+.5f,deepest/Cells+.5f) };
            // Include the true midpoint of even-width islands and narrow strips.
            Vector2 centreOfMass=Vector2.Zero;
            foreach (int i in members) centreOfMass+=new Vector2(i%Cells+.5f,i/Cells+.5f);
            centreOfMass/=members.Count;
            if (centreOfMass!=anchors[0] && component[(int)centreOfMass.Y*Cells+(int)centreOfMass.X]==part)
                anchors.Add(centreOfMass);
            foreach (int i in members.OrderByDescending(i=>depth[i]))
            {
                var p=new Vector2(i%Cells+.5f,i/Cells+.5f);
                if (anchors.Any(a=>Vector2.DistanceSquared(a,p)<(members.Count<60 ? .5f : 6f))) continue;
                anchors.Add(p);
                if (anchors.Count==18) break;
            }
            MapLabel? best=null;
            float score=0;
            TryLines([text]);
            int split=Enumerable.Range(0,text.Length).Where(i=>text[i]==' ')
                .OrderBy(i=>Math.Abs(2*i-text.Length)).FirstOrDefault();
            if (split>0) TryLines([text[..split],text[(split+1)..]]);
            if (best!=null) labels.Add(best);

            void TryLines(string[] lines)
            {
                float aspect=lines.Max(line=>measure(line,32,1,false))/32f;
                float height=lines.Length*1.12f;
                float minimum=Math.Min(.45f,.48f/Math.Max(aspect+.28f,height));
                foreach (float degrees in new float[]{0,-20,20,-40,40,-60,60})
                {
                    float angle=degrees*MathF.PI/180;
                    var along=new Vector2(MathF.Cos(angle),MathF.Sin(angle));
                    var down=new Vector2(-along.Y,along.X);
                    float weight=(lines.Length==1?1:.87f)*(1-MathF.Abs(degrees)/480f);
                    foreach (var centre in anchors)
                    {
                        // Increase the box until it crosses a border. Sample the
                        // interior as well so holes and bays stay clear of text.
                        for (float size=score==0 ? minimum : score/weight+.005f;size<30;size*=1.12f)
                        {
                            float w=(aspect+.28f)*size,h=height*size;
                            if (!Fits(centre,along,down,w+.38f,h+.38f)) break;
                            score=size*weight;
                            best=new(lines,centre,size,w,angle);
                        }
                    }
                }
            }

            bool Fits(Vector2 centre,Vector2 along,Vector2 down,float w,float h)
            {
                int nx=(int)MathF.Ceiling(w),ny=(int)MathF.Ceiling(h);
                for (int y=0;y<=ny;y++)
                {
                    var start=centre+down*(h*((float)y/ny-.5f))-along*(w/2);
                    for (int x=0;x<=nx;x++)
                    {
                        var p=start+along*(w*x/nx);
                        if (p.X<0 || p.Y<0 || p.X>=Cells || p.Y>=Cells) return false;
                        int i=(int)p.Y*Cells+(int)p.X;
                        if (component[i]!=part) return false;
                    }
                }
                return true;
            }
        }
        return labels;
    }

    private static void DrawNames(object renderer,OverlayState state,UiRect map,UiRect clip)
    {
        var measure=Measure.CreateDelegate<Func<string,float,float,bool,float>>(renderer);
        var draw=Banner.CreateDelegate<Action<string,UiRect,float,Vector4,float,bool,bool>>(renderer);
        state.Labels??=LayoutLabels(state,measure);
        float scale=Math.Min(map.Width,map.Height)/Cells;
        var offset=(Vector2)Offset.GetValue(renderer)!;
        foreach (var label in state.Labels)
        {
            var centre=new Vector2(map.X,map.Y)+label.Centre*new Vector2(map.Width,map.Height)/Cells;
            float size=Math.Min(84,label.Size*scale);
            float width=label.Width*scale;
            float radius=(width+size*label.Lines.Length*1.12f)/2;
            if (centre.X+radius<clip.X || centre.X-radius>clip.X+clip.Width ||
                centre.Y+radius<clip.Y || centre.Y-radius>clip.Y+clip.Height) continue;
            // Render small lettering at a stable font size, then scale the
            // glyphs into the fitted rectangle instead of dropping the name.
            float fitted=size;
            size=Math.Max(12,size);
            float measured=0;
            foreach (string line in label.Lines)
                measured=Math.Max(measured,measure(line,size,size/32,false));
            float shrink=Math.Min(fitted/size,width/Math.Max(1,measured));
            width=Math.Max(width,measured);
            bool transform=label.Angle!=0 || shrink<1;
            if (transform) Flush.Invoke(renderer,null);
            int first=transform?(int)GlyphCount.GetValue(renderer)!:0;
            float outline=Math.Clamp(size*.045f,.75f,3);
            for (int i=0;i<label.Lines.Length;i++)
            {
                float y=centre.Y+(i-(label.Lines.Length-1)*.5f)*size*1.12f;
                var box=new UiRect(centre.X-width/2,y-size/2,width,size);
                string line=label.Lines[i];
                for (int j=0;j<8;j++)
                {
                    float a=j*MathF.PI/4;
                    draw(line,box with {X=box.X+outline*MathF.Cos(a),Y=box.Y+outline*MathF.Sin(a)},
                        size,new Vector4(1,.88f,.69f,.16f),size/32,false,false);
                }
                draw(line,box,size,new Vector4(.075f,.043f,.03f,.95f),size/32,false,false);
            }
            if (!transform) continue;
            // Same frame-local glyph format as the overview transitions.
            Flush.Invoke(renderer,null);
            int end=(int)GlyphCount.GetValue(renderer)!;
            var vertices=(float[])Glyphs.GetValue(renderer)!;
            if ((end-first)%8!=0 || end>vertices.Length) continue;
            var turn=Matrix3x2.CreateScale(shrink,centre+offset) *
                Matrix3x2.CreateRotation(label.Angle,centre+offset);
            for (int i=first;i<end;i+=8)
            {
                var p=Vector2.Transform(new Vector2(vertices[i],vertices[i+1]),turn);
                vertices[i]=p.X;
                vertices[i+1]=p.Y;
            }
        }
    }
}
