using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// ======================================================================
//  PlacementCodec — the one binary layout of a placed reference and of a navmesh's geometry, shared by the files that keep
//  PlacementExtract's answers on disk: the shared world read's prepared file (WorldReadFile, its cell blobs) and the access
//  checks' saved plugin extractions. Each caller owns how a FormKey is written (its own key table) and passes it in; the
//  layout of everything else is here alone, so the two files cannot drift apart in what they keep of a record.
// ======================================================================

public static class PlacementCodec
{
    /// <summary>Write a placed reference's content after its key: everything <see cref="PlacedRef"/> holds but its FormKey,
    /// which the caller writes (with the entry's own flags) before it. <paramref name="key"/> writes one key, null for none.</summary>
    public static void WriteRef(BinaryWriter w, PlacedRef r, Action<FormKey?> key)
    {
        w.Write(r.RecordType); WriteStr(w, r.EditorId);
        WriteVec(w, r.Position); WriteVec(w, r.Rotation); w.Write(r.Scale);
        key(r.Base);
        w.Write((byte)((r.Persistent ? 1 : 0) | (r.InitiallyDisabled ? 2 : 0) | (r.Deleted ? 4 : 0) | (r.EnableParentOpposite ? 8 : 0) | (r.OpenByDefault ? 16 : 0)));
        key(r.EnableParent);
        w.Write(r.LinkedReferences?.Count ?? -1);
        foreach (var l in r.LinkedReferences ?? Array.Empty<PlacedLink>()) { key(l.Reference); key(l.Keyword); }
        w.Write(r.ActivateParents?.Count ?? -1);
        foreach (var a in r.ActivateParents ?? Array.Empty<PlacedActivateParent>()) { key(a.Reference); w.Write(a.Delay); }
        w.Write(r.Primitive is not null);
        if (r.Primitive is { } pr) { w.Write(pr.Type); WriteVec(w, pr.Bounds); w.Write(pr.Colour is not null); if (pr.Colour is { } pc) WriteVec(w, pc); }
        key(r.EncounterZone);
        w.Write(r.CollisionLayerIndex is not null); if (r.CollisionLayerIndex is { } cl) w.Write(cl);
        w.Write(r.RecordFlags);
        w.Write(r.Scripts?.Count ?? -1);
        foreach (var s in r.Scripts ?? Array.Empty<string>()) w.Write(s);
        key(r.ArmBase); WriteStr(w, r.ArmBaseLink);
        w.Write(r.Teleport is not null);
        if (r.Teleport is { } teleport)
        {
            key(teleport.Door.IsNull ? null : teleport.Door);
            WriteVec(w, teleport.Arrival); WriteVec(w, teleport.Rotation); w.Write(teleport.NoAlarm);
        }
    }

    /// <summary>Read what <see cref="WriteRef"/> wrote, for the reference <paramref name="formKey"/>. <paramref name="key"/>
    /// reads a key that is always there, <paramref name="nkey"/> one that may be none.</summary>
    public static PlacedRef ReadRef(BinaryReader rd, FormKey formKey, Func<FormKey> key, Func<FormKey?> nkey)
    {
        string type = rd.ReadString(); var edid = ReadStr(rd);
        var pos = ReadVec(rd); var rot = ReadVec(rd); float scale = rd.ReadSingle();
        var baseKey = nkey();
        byte b = rd.ReadByte();
        var ep = nkey();
        int nl = rd.ReadInt32(); List<PlacedLink>? links = nl < 0 ? null : new List<PlacedLink>(nl);
        for (int k = 0; k < nl; k++) links!.Add(new PlacedLink(key(), nkey()));
        int na = rd.ReadInt32(); List<PlacedActivateParent>? aps = na < 0 ? null : new List<PlacedActivateParent>(na);
        for (int k = 0; k < na; k++) aps!.Add(new PlacedActivateParent(key(), rd.ReadSingle()));
        PlacedPrimitiveInfo? prim = rd.ReadBoolean() ? new PlacedPrimitiveInfo(rd.ReadString(), ReadVec(rd), rd.ReadBoolean() ? ReadVec(rd) : null) : null;
        var ez = nkey();
        uint? cl = rd.ReadBoolean() ? rd.ReadUInt32() : null;
        uint rf = rd.ReadUInt32();
        int ns = rd.ReadInt32(); List<string>? scripts = ns < 0 ? null : new List<string>(ns);
        for (int k = 0; k < ns; k++) scripts!.Add(rd.ReadString());
        var armBase = nkey(); var armLink = ReadStr(rd);
        PlacedTeleport? teleport = rd.ReadBoolean() ? new PlacedTeleport(nkey() ?? FormKey.Null, ReadVec(rd), ReadVec(rd), rd.ReadBoolean()) : null;
        return new PlacedRef(formKey, type, edid, pos, rot, scale, baseKey, (b & 1) != 0, (b & 2) != 0, (b & 4) != 0, ep, (b & 8) != 0,
                             links, aps, prim, ez, cl, (b & 16) != 0, rf, scripts, armBase, armLink, teleport);
    }

    /// <summary>Write one navmesh's geometry whole, its key first.</summary>
    public static void WriteNavmesh(BinaryWriter w, NavmeshGeometry n, Action<FormKey?> key)
    {
        key(n.FormKey); w.Write(n.Deleted); WriteVec(w, n.Min); WriteVec(w, n.Max);
        w.Write(n.Vertices.Count); foreach (var v in n.Vertices) WriteVec(w, v);
        w.Write(n.Triangles.Count);
        foreach (var tr in n.Triangles) { w.Write(tr.A); w.Write(tr.B); w.Write(tr.C); w.Write(tr.Flags); w.Write(tr.EdgeLink01); w.Write(tr.EdgeLink12); w.Write(tr.EdgeLink20); }
        w.Write(n.EdgeLinks?.Count ?? -1);
        foreach (var e in n.EdgeLinks ?? Array.Empty<NavEdgeLink>()) { key(e.Mesh); w.Write(e.TriangleIndex); w.Write(e.Type); }
        w.Write(n.DoorTriangles?.Count ?? -1);
        foreach (var d in n.DoorTriangles ?? Array.Empty<NavDoorTriangle>()) { key(d.Door); w.Write(d.TriangleBeforeDoor); }
    }

    /// <summary>Read what <see cref="WriteNavmesh"/> wrote.</summary>
    public static NavmeshGeometry ReadNavmesh(BinaryReader rd, Func<FormKey> key)
    {
        var fk = key(); bool del = rd.ReadBoolean(); var min = ReadVec(rd); var max = ReadVec(rd);
        int nv = rd.ReadInt32(); var verts = new List<Vec3>(nv); for (int k = 0; k < nv; k++) verts.Add(ReadVec(rd));
        int nt = rd.ReadInt32(); var tris = new List<NavTri>(nt);
        for (int k = 0; k < nt; k++) tris.Add(new NavTri(rd.ReadInt16(), rd.ReadInt16(), rd.ReadInt16(), rd.ReadInt32(), rd.ReadInt16(), rd.ReadInt16(), rd.ReadInt16()));
        int ne = rd.ReadInt32(); List<NavEdgeLink>? links = ne < 0 ? null : new List<NavEdgeLink>(ne);
        for (int k = 0; k < ne; k++) links!.Add(new NavEdgeLink(key(), rd.ReadInt16(), rd.ReadInt32()));
        int nd = rd.ReadInt32(); List<NavDoorTriangle>? doors = nd < 0 ? null : new List<NavDoorTriangle>(nd);
        for (int k = 0; k < nd; k++) doors!.Add(new NavDoorTriangle(key(), rd.ReadInt16()));
        return new NavmeshGeometry(fk, verts, tris, min, max, links, doors, del);
    }

    public static void WriteStr(BinaryWriter w, string? s) { w.Write(s is not null); if (s is not null) w.Write(s); }
    public static void WriteVec(BinaryWriter w, Vec3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    public static string? ReadStr(BinaryReader r) => r.ReadBoolean() ? r.ReadString() : null;
    public static Vec3 ReadVec(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
}
