using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>Winning cell metadata only; the plane's filed cell is not necessarily where its proposed eye stands.</summary>
sealed class OcclRenderCells
{
    readonly Dictionary<(FormKey World, int X, int Y), WorldCell[]> byGrid;
    internal OcclRenderCells(IEnumerable<WorldCell> cells)
        => byGrid = cells.Where(c => !c.Interior && !c.IsPersistentCell && c.Worldspace is not null && c.Grid is not null)
            .GroupBy(c => (c.Worldspace!.Value, c.Grid!.Value.X, c.Grid.Value.Y)).ToDictionary(g => g.Key, g => g.ToArray());

    internal FormKey At(FormKey world, Vector3 eye)
    {
        if (!float.IsFinite(eye.X) || !float.IsFinite(eye.Y) || !float.IsFinite(eye.Z)
            || Math.Abs((double)eye.X / WorldGrid.Size) >= int.MaxValue - 8
            || Math.Abs((double)eye.Y / WorldGrid.Size) >= int.MaxValue - 8)
            throw new InvalidDataException("The proposed camera is outside the supported grid; keep this view unassessed.");
        var grid = WorldGrid.Of(new(eye.X, eye.Y, eye.Z));
        if (!byGrid.TryGetValue((world, grid.X, grid.Y), out var cells) || cells.Length != 1)
            throw new InvalidDataException("The camera grid has no unique winning cell; keep this view unassessed.");
        return cells[0].Cell;
    }
}

sealed record OcclRenderPlan(string ViewId, string Plane, string Subject, string AnchorCell, string Cell,
    string Worldspace, WorklistShot Shot, Vector3 Eye, Vector3 Look)
{
    internal static OcclRenderPlan Create(OcclDirectedPairResult pair, OcclDirectedViewResult view, OcclRenderCells cells)
    {
        if (view.Disposition != "Candidate" || view.Eye is not { Length: 3 } || view.LookAt is not { Length: 3 }
            || !view.Eye.All(float.IsFinite) || !view.LookAt.All(float.IsFinite)
            || !float.IsFinite(view.Fov) || view.Fov <= 0 || view.Fov >= 179
            || !FormKey.TryFactory(view.Worldspace, out var world) || world == FormKey.Null)
            throw new InvalidDataException("The view has no complete directed camera proof; keep it unassessed.");
        var eye = new Vector3(view.Eye[0], view.Eye[1], view.Eye[2]);
        if (eye == new Vector3(view.LookAt[0], view.LookAt[1], view.LookAt[2]))
            throw new InvalidDataException("The proposed camera has no look direction; keep this view unassessed.");
        // Detached arrays: neither a later result edit nor the renderer may alter this request's identity.
        var shot = new WorklistShot(view.Id, view.Eye.ToArray(), Fov: view.Fov, Aspect: 1f,
            Look: view.LookAt.ToArray(), Nav: "off", Planes: false, Occlusion: "off",
            ViewpointKind: "directed exact-eye station proof", ViewpointEvidence: view.Reason);
        var aim = WorklistIo.Aim(shot);
        var look = WorklistIo.LookFromAngles(eye, aim.Yaw, aim.Pitch);
        if (!float.IsFinite(look.X) || !float.IsFinite(look.Y) || !float.IsFinite(look.Z))
            throw new InvalidDataException("The proposed camera direction is invalid; keep this view unassessed.");
        return new(view.Id, pair.Plane, pair.Content, view.Cell, cells.At(world, eye).ToString(), view.Worldspace, shot, eye, look);
    }
}
