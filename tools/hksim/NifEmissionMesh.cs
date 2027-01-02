using System.Numerics;
using HKSK.Simulation;
using NIFSharp;

/// <summary>Bind the particle-specific stream, independent of render
/// vertices, skin palettes and triangle indices used by the renderer.</summary>
internal sealed class NifEmissionMesh
{
    private sealed record Entry(int Origin, uint Flags, SequenceEmissionMesh Geometry, ushort[] Data,
        int Vertices, int Triangles);

    private readonly Entry[] entries;
    private readonly SequenceMeshVelocity velocity;
    private readonly SequenceMeshEmission mode;
    private readonly Vector3 axis;

    internal NifEmissionMesh(NifModel model, NifItem emitter)
    {
        velocity = (SequenceMeshVelocity)model.GetUInt(emitter, "Initial Velocity Type");
        mode = (SequenceMeshEmission)model.GetUInt(emitter, "Emission Type");
        axis = model.FindItem(emitter, "Emission Axis")?.Value.Get<NifVector3>().ToNumerics()
            ?? throw new InvalidDataException("Missing mesh emission axis.");
        entries = model.GetRefArray(emitter, "Emitter Meshes").Select(Read).ToArray();
        if (entries.Length == 0 || entries.Length != model.GetUInt(emitter, "Num Emitter Meshes"))
            throw new InvalidDataException("Missing particle mesh reference.");

        Entry Read(NifItem node)
        {
            if (node.Name != "BSTriShape") throw new NotSupportedException($"Particle mesh type {node.Name}.");
            var data = new List<ushort>();
            NifItem Field(string name) => model.FindItem(node, name)
                ?? throw new InvalidDataException($"Missing {name} on particle mesh {model.IndexOf(node)}.");
            Vector3[] Vectors(string name) => Field(name).Children.Select(v =>
            {
                var p = v.Value.Get<NifVector3>().ToNumerics();
                data.Add(BitConverter.HalfToUInt16Bits((Half)p.X));
                data.Add(BitConverter.HalfToUInt16Bits((Half)p.Y));
                data.Add(BitConverter.HalfToUInt16Bits((Half)p.Z));
                return p;
            }).ToArray();
            var positions = Vectors("Particle Vertices");
            var normals = Vectors("Particle Normals");
            var faces = Field("Particle Triangles").Children.Select(t =>
            {
                var f = t.Value.Get<NifTriangle>();
                data.Add(f.V1);
                data.Add(f.V2);
                data.Add(f.V3);
                return new SequenceEmissionFace(f.V1, f.V2, f.V3);
            }).ToArray();
            if (positions.Length != model.GetUInt(node, "Num Vertices") ||
                faces.Length != model.GetUInt(node, "Num Triangles") || data.Count != model.GetUInt(node, "Particle Data Size"))
                throw new InvalidDataException("Inconsistent particle mesh data.");
            return new(model.IndexOf(node), model.GetUInt(node, "Flags"), new(positions, normals, faces),
                [.. data], positions.Length, faces.Length);
        }
    }

    internal object Source => new { velocity = (int)velocity, mode = (int)mode,
        axis = ParticleProbe.Words(axis.X, axis.Y, axis.Z),
        entries = entries.Select(e => new { e.Origin, e.Flags, e.Data, e.Vertices, e.Triangles }) };

    internal SequenceMeshSource Resolve(NifWorld world, SceneLocal system) =>
        new(Array.ConvertAll(entries, e => new SequenceMeshInstance(e.Geometry,
            SequenceEmissionVolume.RelativeTo(system, world.Current(e.Origin)))), mode, velocity, axis);
}
