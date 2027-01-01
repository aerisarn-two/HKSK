namespace HKSK.Simulation;

/// <summary>Primitive hkpShape types supported by the rigid dispatcher.</summary>
public enum RigidShape : byte { Sphere = 1, Box = 4, Capsule = 5 }

/// <summary>Collidable +2A. These index the two axes of the B35320 matrix.</summary>
public enum BodyQuality : byte
{
    Fixed = 0, Keyframed = 1, Debris = 2, DebrisSimpleToi = 3, Moving = 4,
    Critical = 5, Bullet = 6, User = 7, Character = 8, KeyframedReporting = 9
}

/// <summary>Dispatcher +2760 record index. Impact is the discrete copy used at the TOI.</summary>
public enum CollisionClass : byte
{
    Disabled = 0, Discrete = 1, SimpleToi = 2, FullToi = 3, Higher = 4,
    Critical = 5, Character = 6, Impact = 7
}

/// <summary>Skyrim dispatcher slots and their stream commands at entry +1 and +0.</summary>
public enum AgentSlot : byte { Delegate = 1, Gsk = 10, BoxBox = 12 }
public enum AgentCommand : byte { Call = 2, CallWithTime = 4, Delegate = 6 }
public enum ChildAgent : byte { None = 0, SphereSphere = 29, SphereCapsule = 31, SphereBox = 35, CapsuleCapsule = 36 }

/// <summary>B56FD0. ExistingOnly still replaces a mismatched nonzero quality.</summary>
public enum FilterUpdate : byte { FullCheck = 0, ExistingOnly = 1 }
public enum EntityActivation : byte { DoNotActivate = 0, Activate = 1 }
public enum CollectionFilter : byte { Ignore = 0, Process = 1 }

/// <summary>Skyrim filter word, low seven bits.</summary>
public enum CollisionLayer : byte
{
    Static = 1, Biped = 8, CharacterController = 30, DeadBiped = 32, BipedNoController = 33,
    CustomPick1 = 43, Ik = CustomPick1, CustomPick2 = 44
}
