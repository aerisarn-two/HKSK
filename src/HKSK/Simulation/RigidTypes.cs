namespace HKSK.Simulation;

/// <summary>B56FD0. ExistingOnly still replaces a mismatched nonzero quality.</summary>
public enum FilterUpdate : byte { FullCheck = 0, ExistingOnly = 1 }
public enum EntityActivation : byte { DoNotActivate = 0, Activate = 1 }
public enum CollectionFilter : byte { Ignore = 0, Process = 1 }

/// <summary>Skyrim filter word, low seven bits. Layers used by 104B173.</summary>
internal enum CollisionLayer : byte { Biped = 8, DeadBiped = 32, BipedNoController = 33 }
