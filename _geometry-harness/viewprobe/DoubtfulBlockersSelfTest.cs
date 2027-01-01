using System.Numerics;
using SkyRender;
using SkyRender.Character;
using SkyWright.Engine;

namespace ViewProbe;

static class DoubtfulBlockersSelfTest
{
    /// <summary>A target seen along +X, behind one object at a time; the depth buffers are filled by hand.</summary>
    internal static void Run(Action<string, bool, bool> check)
    {
        const int w = OcclusionPixelScore.Width, h = OcclusionPixelScore.Height, at = 600 * w + 600;
        static RefOcclusion Place(string name, float x, float y, bool movable = false, bool drawn = true)
        {
            var r = new RefOcclusion { Ref = new SceneRef(name + ".nif", new(x, y, 0), default, 1f, false, BaseEditorId: name)
                { Movable = movable, RecordBounds = (new(-50, -50, -50), new(50, 50, 50)) } };
            if (drawn) { r.Min = new(x - 50, y - 50, -50); r.Max = new(x + 50, y + 50, 50); r.Meshes.Add(new GlMesh()); }
            return r;
        }
        BlockerCheck? Check(RefOcclusion blocker, bool? lacking, float scene, float without, bool doubtSubject = false)
        {
            var target = Place("Target", 1000, 0); var part = new ShapeOcclusion { World = new(new(1000, 0, 0), 50) };
            target.Parts.Add(part);
            var state = new OcclusionState(Array.Empty<PlaneRender>()); state.Refs.Add(target); state.Refs.Add(blocker);
            if (lacking is { } missing) state.DepthDoubts[blocker.Ref.MeshRelPath] = missing;
            if (doubtSubject) state.DepthDoubts[target.Ref.MeshRelPath] = false;
            float[] Depth(float d) { var b = Enumerable.Repeat(1f, w * h).ToArray(); b[at] = d; return b; }
            return new DoubtfulBlockers(state, new HashSet<ShapeOcclusion> { part }).Check(target, part, default,
                Depth(.5f), Depth(scene), Depth(without), w, h, (_, _, _) => new Vector3(500, 0, 0));
        }
        var gate = Check(Place("Gate", 500, 0, movable: true), null, .3f, .5f);
        check("DB1 a switched object in front is named, and the pixel it hides is counted", gate is { InBandPastFixed: 1, Missing: null } && gate.Moving!.StartsWith("Gate"), true);
        check("DB2 a fixed object behind the switched one still hides the shape", Check(Place("Gate", 500, 0, movable: true), null, .3f, .4f) is { InBandPastFixed: 0, Moving: null }, true);
        check("DB3 an undrawn object across the sight line may hide the shape", Check(Place("Bridge", 500, 0, drawn: false), true, .5f, .5f)?.Missing?.StartsWith("Bridge") == true, true);
        check("DB4 an undrawn object off to the side does not matter", Check(Place("Bridge", 500, 400, drawn: false), true, .5f, .5f) is { InBandPastFixed: 1, Missing: null }, true);
        check("DB5 an animated object is not a missing one", Check(Place("Mill", 500, 0), false, .5f, .5f) is { Missing: null }, true);
        check("DB6 a target whose own model is in doubt gives no evidence", Check(Place("Wall", 500, 0), null, .5f, .5f, doubtSubject: true) is null, true);
        var unknown = new RefOcclusion { Ref = new SceneRef("lost.nif", new(0, 9000, 0), default, 1f, false, BaseEditorId: "Lost") };
        check("DB7 an undrawn object of unknown size may hide anything", Check(unknown, true, .5f, .5f)?.Missing?.StartsWith("Lost") == true, true);
    }
}
