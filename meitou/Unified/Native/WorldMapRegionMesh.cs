using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;

namespace Nue.Unified;

internal sealed class WorldMapRegionMesh
{
    private readonly List<Face> faces = [];
    private readonly List<Edge> edges = [];
    private readonly List<Strip> strips = [];
    private readonly record struct Strip(Vector2 A, Vector2 B, Vector2 InA, Vector2 InB, int Region, int Across);
    private readonly int[] cells;
    private readonly int side;

    private readonly record struct Face(Vector2 A, Vector2 B, Vector2 C, int Region);
    private readonly record struct Edge(Vector2 A, Vector2 B, int First, int Second);
    internal WorldMapRegionMesh(int[] cells, int side)
    {
        this.cells = cells;
        this.side = side;
        for (int y = 0; y <= side; y++)
        {
            int x = 0;
            while (x <= side)
            {
                var a = Point(x, y);
                var b = Point(x + 1, y);
                var c = Point(x + 1, y + 1);
                var d = Point(x, y + 1);
                int ka = Cell(x, y), kb = Cell(x + 1, y), kc = Cell(x + 1, y + 1), kd = Cell(x, y + 1);
                if (ka == kb && ka == kc && ka == kd)
                {
                    // Coalesce uninterrupted fill into a strip.
                    int end = x + 1;
                    while (end <= side && Cell(end + 1, y) == ka && Cell(end + 1, y + 1) == ka) end++;
                    b = Point(end, y);
                    c = Point(end, y + 1);
                    Add(a, b, c, ka);
                    Add(a, c, d, ka);
                    x = end;
                    continue;
                }

                Split(a, b, c, ka, kb, kc);
                Split(a, c, d, ka, kc, kd);
                x++;
            }
        }
        SmoothBorders();
        BuildStrips();
        edges.Clear();
    }

    // Move shared vertices together so the fill and both sides of a border
    // remain joined. Pin junctions and the ends of open coastlines.
    private void SmoothBorders()
    {
        var neighbours = new Dictionary<Vector2,List<Vector2>>();
        void Link(Vector2 a,Vector2 b)
        {
            if (!neighbours.TryGetValue(a,out var list)) neighbours[a]=list=new(2);
            list.Add(b);
        }
        foreach (var e in edges) { Link(e.A,e.B); Link(e.B,e.A); }
        var points=neighbours.Keys.ToDictionary(p=>p);
        for (int pass=0;pass<4;pass++)
        {
            var next=new Dictionary<Vector2,Vector2>(points);
            foreach (var (p,pair) in neighbours)
                if (pair.Count==2)
                    next[p]=points[p]*.5f+(points[pair[0]]+points[pair[1]])*.25f;
            points=next;
        }
        Vector2 Move(Vector2 p)=>points.GetValueOrDefault(p,p);
        for (int i=0;i<edges.Count;i++)
        {
            var e=edges[i];
            edges[i]=e with {A=Move(e.A), B=Move(e.B)};
        }
        for (int i=0;i<faces.Count;i++)
        {
            var f=faces[i];
            faces[i]=f with {A=Move(f.A), B=Move(f.B), C=Move(f.C)};
        }
    }

    private void BuildStrips()
    {
        // Split puts First to the left of A -> B. Reverse the other side
        // so each territory has its own inward join even at a three-way fork.
        var joins = new Dictionary<(Vector2 Point, int Region), Vector2>();
        void Accumulate(Vector2 a, Vector2 b, int region)
        {
            if (region < 0) return;
            var d = Vector2.Normalize(b-a);
            var normal = new Vector2(-d.Y,d.X);
            joins[(a,region)] = joins.GetValueOrDefault((a,region)) + normal;
            joins[(b,region)] = joins.GetValueOrDefault((b,region)) + normal;
        }
        foreach (var e in edges)
        {
            if (e.A == e.B) continue;
            Accumulate(e.A,e.B,e.First);
            Accumulate(e.B,e.A,e.Second);
        }

        // Intersect the offset lines along their angle bisector. Limit the
        // extension at sharp turns so narrow hooks cannot grow long spikes.
        foreach (var (key,sum) in joins)
        {
            float length = sum.Length();
            joins[key] = length < .001f ? Vector2.Zero : sum / length * Math.Min(1.35f,2f/length);
        }
        // Stop the two inward rays before their intersection. Capping only
        // the projected width can still fold a quad at an asymmetric bend.
        static float Cross(Vector2 a,Vector2 b) => a.X*b.Y-a.Y*b.X;
        void Limit(Vector2 p,Vector2 q,int region)
        {
            if (region < 0) return;
            var left=joins[(p,region)];
            var right=joins[(q,region)];
            float det=Cross(left,right);
            if (det<=0) return;
            float scale=.9f*side/(MaxRimCells*det);
            float a=Cross(q-p,right)*scale;
            float b=Cross(q-p,left)*scale;
            if (a<1) joins[(p,region)]=left*Math.Max(0,a);
            if (b<1) joins[(q,region)]=right*Math.Max(0,b);
        }
        foreach (var e in edges)
        {
            if (e.A == e.B) continue;
            Limit(e.A,e.B,e.First);
            Limit(e.B,e.A,e.Second);
        }
        void AddSide(Vector2 a,Vector2 b,int region,int across)
        {
            if (region < 0) return;
            strips.Add(new(a,b,joins[(a,region)],joins[(b,region)],region,across));
        }
        foreach (var e in edges)
        {
            if (e.A == e.B) continue;
            AddSide(e.A,e.B,e.First,e.Second);
            AddSide(e.B,e.A,e.Second,e.First);
        }
    }

    private const float MaxRimCells = .55f;

    private Vector2 Point(int x, int y) =>
        new(Math.Clamp((x - .5f) / side, 0, 1), Math.Clamp((y - .5f) / side, 0, 1));

    private int Cell(int x, int y) =>
        cells[Math.Clamp(y - 1, 0, side - 1) * side + Math.Clamp(x - 1, 0, side - 1)];

    private void Add(Vector2 a, Vector2 b, Vector2 c, int region)
    {
        if (region >= 0) faces.Add(new(a, b, c, region));
    }

    private void Split(Vector2 a, Vector2 b, Vector2 c, int ka, int kb, int kc)
    {
        if (ka == kb && kb == kc)
        {
            Add(a, b, c, ka);
            return;
        }
        if (ka == kb || kb == kc || kc == ka)
        {
            if (ka == kb) (a, b, c, ka, kb, kc) = (c, a, b, kc, ka, kb);
            else if (ka == kc) (a, b, c, ka, kb, kc) = (b, c, a, kb, kc, ka);
            var ab = (a + b) / 2;
            var ca = (c + a) / 2;
            Add(a, ab, ca, ka);
            Add(ab, b, c, kb);
            Add(ab, c, ca, kb);
            edges.Add(new(ab, ca, ka, kb));
            return;
        }
        var m = (a + b + c) / 3;
        var p = (a + b) / 2;
        var q = (b + c) / 2;
        var r = (c + a) / 2;
        Add(a, p, m, ka);
        Add(a, m, r, ka);
        Add(b, q, m, kb);
        Add(b, m, p, kb);
        Add(c, r, m, kc);
        Add(c, m, q, kc);
        edges.Add(new(p, m, ka, kb));
        edges.Add(new(q, m, kb, kc));
        edges.Add(new(r, m, kc, ka));
    }

    internal int HoveredRegion(UiRect bounds, UiRect clip, Vector2 pointer)
    {
        if (bounds.Width<=0 || bounds.Height<=0 || !clip.Contains(pointer.X,pointer.Y)) return -1;
        float u=(pointer.X-bounds.X)/bounds.Width, v=(pointer.Y-bounds.Y)/bounds.Height;
        int x=Math.Clamp((int)(u*side+.5f),0,side), y=Math.Clamp((int)(v*side+.5f),0,side);
        var a=Point(x,y);
        var c=Point(x+1,y+1);
        // Match Split's diagonal and the midpoint boundaries between unlike cells.
        float fx=(u-a.X)/(c.X-a.X), fy=(v-a.Y)/(c.Y-a.Y);
        float first=1-Math.Max(fx,fy), middle=Math.Abs(fx-fy), diagonal=Math.Min(fx,fy);
        int ka=Cell(x,y), kb=fx>=fy?Cell(x+1,y):Cell(x,y+1), kc=Cell(x+1,y+1);
        if (ka==kb) return diagonal>=.5f?kc:ka;
        if (ka==kc) return middle>=.5f?kb:ka;
        if (kb==kc) return first>=.5f?ka:kb;
        return first>=middle && first>=diagonal?ka:middle>=diagonal?kb:kc;
    }

    internal void DrawNative(object renderer, UiRect bounds, UiRect clip,
        IReadOnlyDictionary<int, Vector3> colours, bool fill, int hovered, float thickness = 1.15f)
    {
        var triangle = AccessTools.Method(renderer.GetType(), "Triangle")
            .CreateDelegate<Action<Vector2, Vector2, Vector2, Vector4>>(renderer);
        var origin = new Vector2(bounds.X, bounds.Y);
        var scale = new Vector2(bounds.Width, bounds.Height);
        bool Visible(Vector2 lo, Vector2 hi) => lo.X <= clip.X + clip.Width && lo.Y <= clip.Y + clip.Height &&
            hi.X >= clip.X && hi.Y >= clip.Y;
        if (fill)
        {
            foreach (var face in faces)
            {
                var a = origin + face.A * scale;
                var b = origin + face.B * scale;
                var c = origin + face.C * scale;
                if (Visible(Vector2.Min(a, Vector2.Min(b,c)), Vector2.Max(a, Vector2.Max(b,c))) &&
                    colours.TryGetValue(face.Region, out var rgb))
                {
                    bool highlighted=face.Region==hovered;
                    if (highlighted) rgb=Vector3.Lerp(rgb,Vector3.One,.3f);
                    triangle(a,b,c,new(rgb,highlighted?.53f:.31f));
                }
            }
        }
        // Meitou can shade a whole triangle with its first vertex colour.
        // Sample a quadratic alpha curve in adjoining subpixel strips instead.
        float cell=Math.Min(scale.X,scale.Y)/side;
        float rim=Math.Min(15f,cell*MaxRimCells);
        float core=Math.Min(rim*.55f,thickness*1.5f);
        int steps=Math.Max(2,(int)MathF.Ceiling((rim-core)*1.5f));
        var padding=new Vector2(rim*1.35f);
        foreach (var strip in strips)
        {
            var a=origin+strip.A*scale;
            var b=origin+strip.B*scale;
            if (!Visible(Vector2.Min(a,b)-padding,Vector2.Max(a,b)+padding)) continue;
            if (!colours.TryGetValue(strip.Region,out var rgb)) continue;

            // A common core width keeps joins continuous where a political
            // boundary meets the coast. Water gets no strip.
            var innerA=a+strip.InA*core;
            var innerB=b+strip.InB*core;
            bool hot=hovered>=0 && (strip.Region==hovered || strip.Across==hovered);
            // Reduce the pastel base while retaining each side's region hue.
            float neutral=Math.Min(rgb.X,Math.Min(rgb.Y,rgb.Z));
            var tint=rgb-new Vector3(neutral*.6f);
            var ink=new Vector4(tint*.36f,hot?.68f:.56f);
            triangle(a,b,innerB,ink);
            triangle(a,innerB,innerA,ink);

            float opacity=strip.Region==hovered ? .68f : .56f;
            for (int i=1;i<=steps;i++)
            {
                float distance=core+(rim-core)*i/steps;
                var outerA=a+strip.InA*distance;
                var outerB=b+strip.InB*distance;
                float fade=1-(i-.5f)/steps;
                var shadow=new Vector4(tint*.6f,opacity*fade*fade);
                triangle(innerA,innerB,outerB,shadow);
                triangle(innerA,outerB,outerA,shadow);
                innerA=outerA;
                innerB=outerB;
            }
        }
    }
}
