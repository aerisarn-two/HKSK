"""Differential checks against isolated AE 1.7.104 routines, without launching the game."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile

from unicorn import Uc, UC_ARCH_X86, UC_MODE_64, UC_PROT_READ, UC_PROT_EXEC, UC_PROT_WRITE, UcError
from unicorn import x86_const as x

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "exe-re"))
from pe import PE
from native_tracks import bank_samples, track_vectors
from native_movement import Movement

SHA = "30af638e6b0fa0d310985eb71e97e77bd5a0c3b22a6bf47baffcd59ed1a12ac7"
STACK = 0x10fff8
RETURN = 0x120000
TLS = 0x121000
A, B, OUT = 0x130000, 0x130100, 0x130200
EFFECT, CONTEXT, GRAPH, INFOS = 0x131000, 0x132000, 0x133000, 0x134000


def bits(value):
    return struct.unpack("<I", struct.pack("<f", value))[0]


class Native:
    def __init__(self, path):
        pe = PE(path)
        if hashlib.sha256(pe.d).hexdigest() != SHA:
            raise ValueError("Expected the verified 1.7.104 unpacked executable")
        base = self.base = pe.image_base
        # hkClassEnum::Item arrays, before the packed request arguments
        # are interpreted by B4D3F0 and B56FD0.
        for rva, names in (
            (0x19ee360, ("MOTION_INVALID","MOTION_DYNAMIC","MOTION_SPHERE_INERTIA","MOTION_BOX_INERTIA",
                         "MOTION_KEYFRAMED","MOTION_FIXED","MOTION_THIN_BOX_INERTIA","MOTION_CHARACTER")),
            (0x19ec4c0, ("HK_UPDATE_FILTER_ON_ENTITY_FULL_CHECK",
                         "HK_UPDATE_FILTER_ON_ENTITY_DISABLE_ENTITY_ENTITY_COLLISIONS_ONLY")),
            (0x19ec4e0, ("HK_ENTITY_ACTIVATION_DO_NOT_ACTIVATE","HK_ENTITY_ACTIVATION_DO_ACTIVATE")),
            (0x19ec500, ("HK_UPDATE_COLLECTION_FILTER_IGNORE_SHAPE_COLLECTIONS",
                         "HK_UPDATE_COLLECTION_FILTER_PROCESS_SHAPE_COLLECTIONS"))):
            for value,name in enumerate(names):
                number,ptr = struct.unpack_from("<i4xQ",pe.d,pe.va2off(base+rva+16*value))
                if number != value or not pe.d.startswith(name.encode()+b"\0",pe.va2off(ptr)):
                    raise ValueError(f"Unexpected Havok enum {name} at {rva:x}")
        # C1ECA0 writes the same flag tested after each invalidated link,
        # broadphase batch, agent track, initial collision and retry.
        flag = 0x3271428
        if not pe.d.startswith(struct.pack("<2si",b"\x89\x0d",flag-0xc1eca6),pe.va2off(base+0xc1eca0)):
            raise ValueError("Unexpected Havok memory flag writer")
        for site in (0xb6f0d6,0x10d5751,0x10d57fe,0xb6cf94,0xb6dd28):
            if not pe.d.startswith(struct.pack("<2siB",b"\x83\x3d",flag-site-7,1),pe.va2off(base+site)):
                raise ValueError(f"Unexpected Havok memory flag test at {site:x}")
        if (pe.d[pe.va2off(base+0x225ad9):pe.va2off(base+0x225aeb)] !=
                bytes.fromhex("48 8d 8b 78 05 00 00 48 89 4d 18 48 8d 15 9d e8 5d 01") or
                pe.d[pe.va2off(base+0x1804388):pe.va2off(base+0x1804392)] != b"bIsSynced\0"):
            raise ValueError("Unexpected bIsSynced string slot")
        # CRT constructors for the three per-caster flags copied at 54B580.
        for site, key, slot, name in ((0x9024d, 0x1804388, 0x32047c0, b"bIsSynced"),
                                      (0x9020d, 0x18e9ad8, 0x32047c8, b"FootIKEnable"),
                                      (0x9028d, 0x18e9ae8, 0x32047d0, b"bLegCastResults")):
            offset = pe.va2off(base+site)
            if (pe.d[offset:offset+14] != struct.pack("<3si3si", b"\x48\x8d\x15", key-site-7,
                                                      b"\x48\x8d\x0d", slot-site-14) or
                    not pe.d.startswith(name+b"\0", pe.va2off(base+key))):
                raise ValueError(f"Unexpected foot registry variable {name}")
        # 224BE0 constructs the string table returned by 1544F0.
        if pe.d[pe.va2off(base+0x225971):pe.va2off(base+0x225983)] != bytes.fromhex(
                "48 8d 8b 00 05 00 00 48 89 4d 18 48 8d 15 ed e8 5d 01"):
            raise ValueError("Unexpected VelocityZ string slot")
        for tag, table, slot, function in (("JumpAnimEventHandler", 0x19385f8, 1, 0x7cf1e0),
                                            ("hkbStringEventPayload", 0x19dd3d8, 0, 0xae5670),
                                            ("bhkCharacterStateOnGround", 0x1a92808, 8, 0x10c82d0),
                                            ("bhkCharacterStateJumping", 0x1a92640, 8, 0x10c8030),
                                            ("bhkCharacterStateInAir", 0x1a925c8, 8, 0x10c7cc0),
                                            ("bhkCharProxyController", 0x1a89578, 13, 0x1098e90),
                                            ("bhkCharProxyController", 0x1a89578, 11, 0x1098c90),
                                            ("bhkCharProxyController", 0x1a89578, 7, 0x1098b60),
                                            ("bhkCharProxyController", 0x1a89578, 2, 0x1098920),
                                            ("bhkCharProxyController", 0x1a89578, 3, 0x1098800),
                                            ("bhkCharProxyController", 0x1a89578, 4, 0x1098a30),
                                            ("bhkCharProxyController", 0x1a89578, 5, 0x1098a80),
                                            ("bhkCharProxyController", 0x1a89578, 6, 0x1098b20),
                                            ("bhkCharProxyController", 0x1a89578, 19, 0x10991e0),
                                            ("bhkCharProxyController", 0x1a89578, 8, 0x1098b80),
                                            ("bhkCharProxyController", 0x1a89578, 15, 0x10987c0),
                                            ("bhkCharProxyController", 0x1a89578, 16, 0x1098710),
                                            ("bhkCharRigidBodyController", 0x1a89bf0, 8, 0x109b270),
                                            ("bhkCharRigidBodyController", 0x1a89bf0, 15, 0x109aad0),
                                            ("bhkCharRigidBodyController", 0x1a89bf0, 16, 0x109aa00),
                                            ("bhkCharProxyController", 0x1a89578, 12, 0x1098e20),
                                            ("Actor", 0x191c0e8, 1, 0x6b21b0),
                                            ("Actor", 0x191c0d0, 1, 0x6b1ab0),
                                            ("Actor", 0x191c100, 1, 0x6b62e0),
                                            ("Actor", 0x191bec0, 1, 0x6b61a0),
                                            ("TESActionData", 0x18058f8, 5, 0x78db80),
                                            ("Actor", 0x191bec0, 2, 0x6b60b0),
                                            ("Actor", 0x191bec0, 14, 0x6b1160),
                                            ("BShkbAnimationGraph", 0x1a07d78, 1, 0xbd3660),
                                            ("Actor", 0x191bec0, 16, 0x6b6280),
                                            ("Actor", 0x191bec0, 18, 0x6b61c0),
                                            ("Actor", 0x191c018, 6, 0x6b5500),
                                            ("Actor", 0x191b548, 0x70, 0x2ebce0),
                                            ("Actor", 0x191b548, 0x79, 0x6b6300),
                                            ("Actor", 0x191b548, 0x7f, 0x2ef5f0),
                                            ("Actor", 0x191b548, 0x20, 0x2fa0a0),
                                            ("Actor", 0x191b548, 0x48, 0x671bf0),
                                            ("TESNPC", 0x185ec20, 0x20, 0x146790),
                                            ("Actor", 0x191b548, 0x99, 0x6879a0),
                                            ("Actor", 0x191b548, 0xc8, 0x689370),
                                            ("Actor", 0x191b548, 0xa9, 0x6770a0),
                                            ("Actor", 0x191b548, 0x11b, 0x6b15f0),
                                            ("Actor", 0x191b548, 0x11c, 0x6b1620),
                                            ("Actor", 0x191b548, 0xaf, 0x67d370),
                                            ("Actor", 0x191b548, 0xb0, 0x67d3a0),
                                            ("Actor", 0x191b548, 0xe3, 0x6c9850),
                                            ("Actor", 0x191b548, 0x11a, 0x6b1580),
                                            ("Actor", 0x191b548, 0xa4, 0x673820),
                                            ("MovementControllerNPC", 0x192f0e8, 7, 0x1213180),
                                            ("MovementControllerNPC", 0x192f0e8, 3, 0x1213580),
                                            ("MovementMessageMovementTypeChange", 0x19310a0, 1, 0x7a73e0),
                                            ("MovementTweenerArbiter", 0x1ac97f0, 7, 0x1230dd0),
                                            ("MovementTweenerArbiter", 0x1ac97f0, 8, 0x1230e20),
                                            ("MovementTweenerAgentAnimationDriven", 0x1932118, 2, 0x7aadc0),
                                            ("MovementTweenerAgentAnimationDriven", 0x19320a8, 6, 0x7aab80),
                                            ("MovementTweenerAgentAnimationDriven", 0x19320a8, 9, 0x7aac20),
                                            ("MovementTweenerAgentAnimationDriven", 0x1932118, 3, 0x7aae50),
                                            ("PlayerCharacter", 0x19296c0, 0xc8, 0x689370),
                                            ("PlayerCharacter", 0x192a298, 1, 0x6b21b0),
                                            ("PlayerCharacter", 0x19296c0, 0x70, 0x747af0),
                                            ("PlayerCharacter", 0x19296c0, 0x71, 0x76b0b0),
                                            ("ahkpCharacterProxy", 0x1a96970, 3, 0xb9f720),
                                            ("bhkCharProxyController", 0x1a89540, 1, 0x10976a0),
                                            ("ahkpCharacterProxy", 0x1a96970, 4, 0xba04d0),
                                            ("hkpBoxShape", 0x19e6e00, 7, 0xb37190),
                                            ("hkpBoxShape", 0x19e6e00, 8, 0xb37200),
                                            ("hkpTriangleShape", 0x19ea130, 1, 0xaa2c30),
                                            ("hkpTriangleShape", 0x19ea130, 7, 0xb444d0),
                                            ("hkpTriangleShape", 0x19ea130, 8, 0xb445a0),
                                            ("hkpTriangleShape", 0x19ea130, 16, 0xb43d80),
                                            ("hkpCapsuleShape", 0x19e7248, 17, 0xb3b7e0),
                                            ("hkpCapsuleShape", 0x19e7248, 7, 0xb3b840),
                                            ("hkpCapsuleShape", 0x19e7248, 8, 0xb3b8f0),
                                            ("hkpCapsuleShape", 0x19e7248, 14, 0xb3b730),
                                            ("hkpCapsuleShape", 0x19e7248, 15, 0xb3b7a0),
                                            ("hkpBoxShape", 0x19e6e00, 14, 0xb37060),
                                            ("hkpBoxShape", 0x19e6e00, 15, 0xb370a0),
                                            ("hkpGskBaseAgent", 0x1a1ee58, 0, 0xcc3320),
                                            ("hkpGskBaseAgent", 0x1a1ee58, 4, 0xcc29a0),
                                            ("hkpGskBaseAgent", 0x1a1ee58, 5, 0xcc1d30),
                                            ("hkpGskBaseAgent", 0x1a1ee58, 7, 0xcc2ed0),
                                            ("hkpPhantomBroadPhaseListener", 0x19f4f98, 1, 0xb7b360),
                                            ("hkpPhantomBroadPhaseListener", 0x19f4f98, 2, 0xb7b3e0),
                                            ("hkpEntityEntityBroadPhaseListener", 0x19f5e18, 1, 0xb7b480),
                                            ("hkpEntityEntityBroadPhaseListener", 0x19f5e18, 2, 0xb7b4f0),
                                            ("hkpLimitedHingeConstraintData", 0x19f2d88, 11, 0xb64d70),
                                            ("Factory@hkpSimpleConstraintContactMgr", 0x19f6140, 3, 0xb7de60),
                                            ("hkpSimulationIsland", 0x19f5e38, 0, 0xb7c190),
                                            ("hkpDefaultWorldMaintenanceMgr", 0x19f6350, 4, 0xb80a80),
                                            ("hkpDefaultWorldMaintenanceMgr", 0x19f6350, 3, 0xb80a60),
                                            ("hkpSimulationIsland", 0x19f5e38, 3, 0xb7bd50),
                                            ("hkpSimulationIsland", 0x19f5e38, 4, 0xb7bd70),
                                            ("hkpSimulationIsland", 0x19f5e38, 5, 0xb7bd90),
                                            ("hkpBallAndSocketConstraintData", 0x19f2a20, 11, 0xb65cc0),
                                            ("hkpSimpleContactConstraintData", 0x19f6090, 11, 0xb8cf10),
                                            ("hkpSimpleContactConstraintData", 0x19f6090, 18, 0xb8ced0),
                                            ("hkpSimpleContactConstraintData", 0x19f6090, 19, 0xb8cf20),
                                            ("hkpSimpleContactConstraintData", 0x19f6090, 20, 0xb8d030),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 3, 0xb7d3b0),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 4, 0xb7d6f0),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 5, 0xb7d730),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 6, 0xb7d840),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 9, 0xb7e190),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 17, 0xb7dbe0),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 18, 0xb7dcf0),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 14, 0xb7dd60),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 15, 0xb7dd80),
                                            ("hkpBoxMotion", 0x19eb900, 10, 0xb69500),
                                            ("hkpBoxMotion", 0x19eb900, 0, 0xb4c320),
                                            ("hkpKeyframedRigidMotion", 0x19eb528, 25, 0xb4f650),
                                            ("hkpFixedRigidMotion", 0x19eb738, 10, 0xb670b0),
                                            ("hkpKeyframedRigidMotion", 0x19eb528, 10, 0xb670b0),
                                            ("hkpContinuousSimulation", 0x1a96198, 21, 0x10d70c0),
                                            ("hkpDefaultToiResourceMgr", 0x1a97f80, 3, 0x11075d0),
                                            ("hkpDefaultToiResourceMgr", 0x1a97f80, 6, 0x11076b0),
                                            ("hkpContinuousSimulation", 0x1a96198, 19, 0x10d63d0),
                                            ("hkpContinuousSimulation", 0x1a96198, 20, 0x10d6810),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 7, 0xb7d9f0),
                                            ("hkpSimpleConstraintContactMgr", 0x19f6168, 8, 0xb7db50),
                                            ("hkpSimulation", 0x19f4930, 3, 0xb6cd40),
                                            ("hkpSimulation", 0x19f4930, 6, 0xb6d0a0),
                                            ("hkpSimulation", 0x19f4930, 12, 0xb6da60),
                                            ("hkpContinuousSimulation", 0x1a96198, 12, 0x10d4650),
                                            ("hkpContinuousSimulation", 0x1a96198, 14, 0x10d46d0),
                                            ("hkpContinuousSimulation", 0x1a96198, 6, 0x10d4310),
                                            ("hkpContinuousSimulation", 0x1a96198, 3, 0xb6cd40),
                                            ("hkpContinuousSimulation", 0x1a96198, 5, 0xb6cee0),
                                            ("hkpSimulation", 0x19f4930, 18, 0xb53100),
                                            ("hkpContinuousSimulation", 0x1a96198, 18, 0x10d4610),
                                            ("hkpContinuousSimulation", 0x1a96198, 17, 0x10d5600),
                                            ("hkpKeyframedRigidMotion", 0x19eb528, 16, 0xb4f5d0),
                                            ("hkpKeyframedRigidMotion", 0x19eb528, 17, 0xb4f5f0),
                                            ("hkpBoxMotion", 0x19eb900, 16, 0xb4f5d0),
                                            ("hkpBoxMotion", 0x19eb900, 14, 0xb4f580),
                                            ("hkpBoxMotion", 0x19eb900, 17, 0xb4f5f0),
                                            ("hkpRagdollConstraintData", 0x19f33d8, 11, 0xb659b0),
                                            ("hkpCachingShapePhantom", 0x19f4688, 6, 0xb661c0),
                                            ("hkpCachingShapePhantom", 0x19f4688, 8, 0xb66850),
                                            ("hkpCachingShapePhantom", 0x19f4688, 9, 0xb66bd0),
                                            ("hkpCachingShapePhantom", 0x19f4688, 10, 0xb66a50),
                                            ("hkpCachingShapePhantom", 0x19f4688, 11, 0xb66660),
                                            ("hkpCachingShapePhantom", 0x19f4688, 13, 0xb66c20),
                                            ("hkpCachingShapePhantom", 0x19f4688, 15, 0xb661d0),
                                            ("hkpSphereBoxAgent", 0x1a1a708, 4, 0xc86a90),
                                            ("hkpSphereBoxAgent", 0x1a1a708, 5, 0xcc1d30),
                                            ("hkpSphereSphereAgent", 0x1a1a2e8, 7, 0xc81a90),
                                            ("hkpSphereSphereAgent", 0x1a1a2e8, 10, 0xb3f890),
                                            ("hkpSphereCapsuleAgent", 0x1a1a370, 10, 0xb3f890),
                                            ("hkpSphereBoxAgent", 0x1a1a708, 10, 0xb3f890),
                                            ("hkpCapsuleCapsuleAgent", 0x1a1a570, 10, 0xb3f890),
                                            ("hkpSphereSphereAgent", 0x1a1a2e8, 6, 0xc813f0),
                                            ("hkpSphereBoxAgent", 0x1a1a708, 6, 0xc86710),
                                            ("hkpSphereCapsuleAgent", 0x1a1a370, 6, 0xc82b70),
                                            ("hkpSphereBoxAgent", 0x1a1a708, 7, 0xc87240),
                                            ("hkpSphereCapsuleAgent", 0x1a1a370, 7, 0xc82520),
                                            ("hkpCapsuleCapsuleAgent", 0x1a1a570, 7, 0xc849b0),
                                            ("hkpCapsuleCapsuleAgent", 0x1a1a570, 4, 0xc84390),
                                            ("hkpCapsuleCapsuleAgent", 0x1a1a570, 6, 0xc84b20),
                                            ("hkpCapsuleCapsuleAgent", 0x1a1a570, 5, 0xcc1d30),
                                            ("hkpCapsuleTriangleAgent", 0x1a1a5f8, 4, 0xc84f40),
                                            ("hkpCapsuleTriangleAgent", 0x1a1a5f8, 5, 0xcc1d30),
                                            ("hkpSphereCapsuleAgent", 0x1a1a370, 4, 0xc81c70),
                                            ("hkpSphereCapsuleAgent", 0x1a1a370, 5, 0xcc1d30),
                                            ("hkpClosestCdPointCollector", 0x19568f0, 1, 0xb3b650),
                                            ("bhkCharacterPointCollector", 0x1a96730, 1, 0x10dd570),
                                            ("bhkCharacterPointCollector", 0x1a96730, 2, 0x10dd880),
                                            ("hkpSphereShape", 0x19e7178, 7, 0xb3a9c0),
                                            ("hkpSphereShape", 0x19e7178, 8, 0xb3a9f0),
                                            ("hkp3AxisSweep", 0x1a0ff38, 5, 0xc08250),
                                            ("hkp3AxisSweep", 0x1a0ff38, 6, 0xc07e90),
                                            ("hkp3AxisSweep", 0x1a0ff38, 8, 0xc09300),
                                            ("hkp3AxisSweep", 0x1a0ff38, 11, 0xc0a2f0),
                                            ("hkp3AxisSweep", 0x1a0ff38, 12, 0xc0b130),
                                            ("hkp3AxisSweep", 0x1a0ff38, 19, 0xc0ce00),
                                            ("hkp3AxisSweep", 0x1a0ff38, 30, 0xc10200),
                                            ("bhkCollisionFilter", 0x1a82618, 1, 0x107c570),
                                            ("bhkCollisionFilter", 0x1a82670, 1, 0x107c6f0),
                                            ("bhkQuadOrientationController", 0x1a92d08, 4, 0x10c9fb0),
                                            ("bhkQuadOrientationController", 0x1a92d08, 7, 0x10ca420),
                                            ("bhkQuadOrientationController", 0x1a92d08, 2, 0x10c9ca0),
                                            ("bhkQuadOrientationController", 0x1a92d08, 3, 0x10c9e60),
                                            ("bhkQuadOrientationController", 0x1a92d08, 8, 0x10ca460),
                                            ("bhkQuadOrientationController", 0x1a92d08, 9, 0x10ca590),
                                            ("bhkBipedOrientationController", 0x1a8ab30, 4, 0x10a08a0),
                                            ("bhkBipedOrientationController", 0x1a8ab30, 7, 0x10a09b0),
                                            ("BGSFootIkRaycastInterfaceDB", 0x18e9d20, 1, 0x54ac90),
                                            ("BGSFootIkRaycastInterfaceDB", 0x18e9d20, 2, 0x54aef0),
                                            ("CachedRaycastData", 0x18e9d40, 1, 0x54b1e0),
                                            ("CachedRaycastData", 0x18e9d40, 2, 0x54af00),
                                            ("NiControllerManager", 0x1a51d70, 25, 0xf4f420),
                                            ("NiControllerSequence", 0x1a525c8, 37, 0xf57ed0),
                                            ("NiFloatInterpolator", 0x1a53598, 41, 0xf616a0),
                                            ("NiBlendFloatInterpolator", 0x1a54e08, 41, 0xf68a10),
                                            ("NiBlendFloatInterpolator", 0x1a54e08, 57, 0xf5c410),
                                            ("NiBlendFloatInterpolator", 0x1a54e08, 58, 0xf5c550),
                                            ("NiBoolInterpolator", 0x1a56fe0, 42, 0xf75b20),
                                            ("NiBlendBoolInterpolator", 0x1a563d0, 42, 0xf72c00),
                                            ("BGSGamebryoSequenceGeneratorHolderSingleton", 0x18e9e18, 1, 0x54c830),
                                            ("BGSGamebryoSequenceGeneratorHolderSingleton", 0x18e9e18, 2, 0x54ca10),
                                            ("BGSGamebryoSequenceGeneratorHolderSingleton", 0x18e9e18, 3, 0x54ca40),
                                            ("BGSGamebryoSequenceGenerator", 0x19fb808, 4, 0xbaf630),
                                            ("BGSGamebryoSequenceGenerator", 0x19fb808, 5, 0xbaf650),
                                            ("BGSGamebryoSequenceGenerator", 0x19fb808, 7, 0xbaf930),
                                            ("MovementMessageJump", 0x1ac4f70, 1, 0x121b350)):
            if base+table not in pe.rtti_vftables(tag) or pe.qword(base+table+8*slot) != base+function:
                raise ValueError(tag)
        from native_channels import CHANNELS
        for i, (_, kind, function) in enumerate(CHANNELS):
            tag = f"?$BSTAnimationGraphDataChannel@VActor@@{kind}Channel@@"
            table = base+0x191c240+32*i
            if table not in pe.rtti_vftables(tag) or pe.qword(table+8) != base+function:
                raise ValueError(tag)
        for table, tag, generate, sync in (
            (0x19e2d88, "hkbBlendingTransitionEffect", 0xb1b9c0, 0xb1ba30),
            (0x19e2fa0, "hkbGeneratorTransitionEffect", 0xb1cdb0, 0xb1cdd0),
            (0x19de110, "hkbBlenderGenerator", 0xb01df0, 0xb01e50),
            (0x19de8b0, "hkbPoseMatchingGenerator", 0xb01df0, 0xb04bb0),
            (0x19de528, "hkbManualSelectorGenerator", 0xb037f0, 0xb03820),
            (0x19e3418, "hkbClipGenerator", 0xae87d0, 0xae8d00),
            (0x19de798, "hkbModifierGenerator", 0xb03d40, 0xb03f00),
            (0x19e37f0, "hkbStateMachine", 0xaf3710, 0xaf3740),
            (0x19c09f0, "hkbBehaviorGraph", 0xacc560, 0xacc590),
            (0x19ddfc0, "hkbBehaviorReferenceGenerator", 0xae7230, 0xae7260),
            (0x1a03b98, "BSiStateTaggingGenerator", 0xbb5770, 0xbb5830),
            (0x1a03548, "BSCyclicBlendTransitionGenerator", 0xbb42e0, 0xbb4400),
            (0x1a03348, "BSBoneSwitchGenerator", 0xbb35e0, 0xadc030),
            (0x1a038e8, "BSOffsetAnimationGenerator", 0xbb4c80, 0xbb4d60),
            (0x19dea60, "hkbReferencePoseGenerator", 0xb05310, 0xadc030),
            (0x19fb808, "BGSGamebryoSequenceGenerator", 0xbaf4f0, 0xadc030),
        ):
            if base + table not in pe.rtti_vftables(tag):
                raise ValueError(tag)
            for slot, function in ((0x17, generate), (0x19, sync)):
                if pe.qword(base + table + 8 * slot) != base + function:
                    raise ValueError((tag, slot))
        if (base+0x1a03168 not in pe.rtti_vftables("BSIStateManagerModifier") or
                pe.qword(base+0x1a03168+12*8) != base+0xbb2b10 or pe.qword(base+0x1a000b8) != base+0xbb2d00):
            raise ValueError("BSIStateManagerModifier clone or listener")
        for tag, table, function in (("hkbModifierList", 0x19e0e00, 0xb137c0),
                                     ("hkbKeyframeBonesModifier", 0x19e1648, 0xb166c0),
                                     ("hkbGetUpModifier", 0x19e0830, 0xb10090),
                                     ("hkbRigidBodyRagdollControlsModifier", 0x19e1948, 0xb17110),
                                     ("hkbPoweredRagdollControlsModifier", 0x19e17e8, 0xb16e30),
                                     ("hkbFootIkControlsModifier", 0x19e03e8, 0xb0a8d0),
                                     ("hkbFootIkModifier", 0x19e0558, 0xb0b670)):
            if base + table not in pe.rtti_vftables(tag) or pe.qword(base + table + 0xb8) != base + function:
                raise ValueError(tag)
        for table, clone in ((0x19e1648, 0xb16640), (0x19e1948, 0xb17090), (0x19e17e8, 0xb16da0)):
            if pe.qword(base + table + 8*12) != base + clone:
                raise ValueError(("drive clone", table))
        for slot, function in ((8, 0xb13630), (9, 0xb13650), (12, 0xb13750)):
            if pe.qword(base + 0x19e0e00 + 8 * slot) != base + function:
                raise ValueError(("hkbModifierList", slot))
        for tag, table, activate, update, deactivate in (
            ("BSBoneSwitchGenerator", 0x1a03348, 0xad20d0, 0xad21e0, 0xad20e0),
            ("BSOffsetAnimationGenerator", 0x1a038e8, 0xbb48a0, 0xbb4b70, 0xbb4940),
            ("hkbModifierList", 0x19e0e00, 0xad20d0, 0xad21e0, 0xad20e0),
            ("hkbTimerModifier", 0x19e1ef0, 0xb18f90, 0xb18fa0, 0xad20e0),
            ("hkbEventsFromRangeModifier", 0x19e01d0, 0xb0a030, 0xb0a110, 0xad20e0),
            ("BSTimerModifier", 0x1a04df8, 0xbbbd20, 0xbbbd30, 0xad20e0),
            ("BSIsActiveModifier", 0x1a04618, 0xbb8550, 0xbb8590, 0xbb85a0),
            ("BSModifyOnceModifier", 0x1a04b10, 0xbbaeb0, 0xad21e0, 0xbbaf10),
            ("BSEventEveryNEventsModifier", 0x1a04088, 0xbb7090, 0xad21e0, 0xad20e0),
            ("BSEventOnDeactivateModifier", 0x1a04280, 0xad20d0, 0xad21e0, 0xbb75c0),
            ("BSEventOnFalseToTrueModifier", 0x1a04380, 0xad20d0, 0xbb7970, 0xad20e0),
            ("BSSpeedSamplerModifier", 0x1a04d08, 0xad20d0, 0xbbba20, 0xad20e0),
            ("hkbDampingModifier", 0x19df728, 0xb07130, 0xad21e0, 0xad20e0),
            ("hkbTwistModifier", 0x19e21d8, 0xb194d0, 0xad21e0, 0xb195a0),
            ("hkbRotateCharacterModifier", 0x19e1aa8, 0xb172a0, 0xb172b0, 0xad20e0),
            ("hkbKeyframeBonesModifier", 0x19e1648, 0xb16150, 0xad21e0, 0xad20e0),
            ("hkbGetUpModifier", 0x19e0830, 0xb0fe50, 0xb0fe70, 0xad20e0),
            ("hkbFootIkModifier", 0x19e0558, 0xb0aee0, 0xb0b0a0, 0xb0b2b0),
            ("hkbFootIkControlsModifier", 0x19e03e8, 0xb0a710, 0xb0a750, 0xad20e0),
            ("BSRagdollContactListenerModifier", 0x1a03038, 0xbb1fa0, 0xbb2370, 0xbb1fc0),
            ("BSInterpValueModifier", 0x1a04548, 0xbb8310, 0xbb8320, 0xad20e0),
            ("BSGetTimeStepModifier", 0x1a04478, 0xad20d0, 0xbb80d0, 0xad20e0),
            ("BSLimbIKModifier", 0x1a046e8, 0xbb8860, 0xbb8920, 0xbb8870),
            ("BSLookAtModifier", 0x1a04898, 0xbb9d90, 0xbba0b0, 0xbb9f00),
        ):
            if base + table not in pe.rtti_vftables(tag):
                raise ValueError(tag)
            for slot, function in ((4, activate), (5, update), (7, deactivate)):
                if pe.qword(base + table + 8 * slot) != base + function:
                    raise ValueError((tag, slot))
        if base + 0x1a080c8 not in pe.rtti_vftables("BSSpeedSamplerDBManager"):
            raise ValueError("BSSpeedSamplerDBManager")
        if (base + 0x1a03108 not in pe.rtti_vftables("BSRagdollContactListenerModifier") or
                base + 0x193bf18 not in pe.rtti_vftables("BSRagdollContactListenerModifierInterface")):
            raise ValueError("Ragdoll contact interfaces")
        for table, slot, function in ((0x1a080c8, 1, 0xbdd870), (0x1a04d08, 12, 0xbbb9d0),
                                      (0x1a04618, 12, 0xbb85d0), (0x1a04618, 23, 0xae6ff0),
                                      (0x1a04898, 23, 0xbba0c0),
                                      (0x1a04478, 12, 0xbb8080), (0x1a04478, 23, 0xae6ff0),
                                      (0x19e0558, 12, 0xb0b620),
                                      (0x1a046e8, 12, 0xbb88d0), (0x1a046e8, 23, 0xbb8930),
                                      (0x18eab58, 1, 0x5527c0), (0x18eab58, 2, 0x5527d0),
                                      (0x18eab58, 3, 0x552a10), (0x18eab48, 0, 0x552df0),
                                      (0x1a03038, 12, 0xbb1f50), (0x1a03108, 0, 0xbb2470), (0x193bf18, 1, 0x7dcc30),
                                      (0x19de8b0, 4, 0xb04330), (0x19de8b0, 5, 0xb048a0),
                                      (0x19de8b0, 6, 0xb048e0), (0x19de8b0, 7, 0xb04910),
                                      (0x19de8b0, 12, 0xb04b30), (0x19de8b0, 1, 0xb04320),
                                      (0x19df728, 12, 0xb07160), (0x19df728, 23, 0xb071b0),
                                      (0x19e03e8, 12, 0xb0a6a0), (0x19e01d0, 12, 0xb0a390),
                                      (0x19e21d8, 12, 0xb196a0), (0x19e21d8, 23, 0xb196f0),
                                      (0x19e1aa8, 12, 0xb172e0), (0x19e1aa8, 23, 0xb17330),
                                      (0x1a04548, 12, 0xbb82c0), (0x1a04548, 23, 0xae6ff0),
                                      (0x1a04088, 6, 0xbb70c0), (0x1a04088, 12, 0xbb71f0),
                                      (0x1a04280, 12, 0xbb7690), (0x1a04380, 12, 0xbb7cd0)):
            if pe.qword(base + table + slot * 8) != base + function:
                raise ValueError((table, slot))
        for slot, function in ((5, 0xacbc60), (6, 0xacc300)):
            if pe.qword(base + 0x19c09f0 + 8 * slot) != base + function:
                raise ValueError(("hkbBehaviorGraph", slot))
        if base + 0x19e0040 not in pe.rtti_vftables("hkbEventDrivenModifier"):
            raise ValueError("hkbEventDrivenModifier")
        for slot, function in ((4, 0xb09ac0), (5, 0xad21e0), (6, 0xb09b60), (9, 0xb09ad0), (12, 0xb09bd0)):
            if pe.qword(base + 0x19e0040 + 8 * slot) != base + function:
                raise ValueError(("hkbEventDrivenModifier", slot))
        if (base + 0x19ddbb0 not in pe.rtti_vftables("hkbExpressionCondition") or
                pe.qword(base + 0x19ddbb0 + 24) != base + 0xb00f20 or
                base + 0x19ddb90 not in pe.rtti_vftables("hkbCompiledExpressionSet")):
            raise ValueError("hkbExpressionCondition")
        if (base + 0x19ddc08 not in pe.rtti_vftables("hkbStringCondition") or
                pe.qword(base + 0x19ddc08 + 24) != base + 0xb01210):
            raise ValueError("hkbStringCondition")
        if base + 0x19dfc78 not in pe.rtti_vftables("hkbEvaluateExpressionModifier"):
            raise ValueError("hkbEvaluateExpressionModifier")
        for slot, function in ((4, 0xb083f0), (5, 0xb08130), (11, 0xb084a0), (12, 0xb08a90)):
            if pe.qword(base + 0x19dfc78 + 8 * slot) != base + function:
                raise ValueError(("hkbEvaluateExpressionModifier", slot))
        if pe.qword(base + 0x19de798 + 8 * 9) != base + 0xb03bb0:
            raise ValueError(("hkbModifierGenerator", 9))
        for slot, function in ((4, 0xaf2340), (5, 0xaf2690), (6, 0xaf2940), (7, 0xaf2950), (9, 0xaf2aa0)):
            if pe.qword(base + 0x19e37f0 + 8 * slot) != base + function:
                raise ValueError(("hkbStateMachine", slot))
        for slot, function in ((4, 0xb034e0), (5, 0xb03500), (9, 0xb03600)):
            if pe.qword(base + 0x19de528 + 8 * slot) != base + function:
                raise ValueError(("hkbManualSelectorGenerator", slot))
        for slot, function in ((4, 0xb018b0), (5, 0xb01990), (7, 0xb01b00), (9, 0xb01bb0),
                               (26, 0xadc050), (27, 0xb02500)):
            if pe.qword(base + 0x19de110 + 8 * slot) != base + function:
                raise ValueError(("hkbBlenderGenerator", slot))
        for slot, function in ((4, 0xb1c8a0), (5, 0xb1c9b0), (7, 0xb1cac0), (8, 0xb1cad0),
                               (9, 0xb1cae0), (12, 0xb1cd60), (28, 0xb1cff0), (32, 0xb1d050)):
            if pe.qword(base + 0x19e2fa0 + 8 * slot) != base + function:
                raise ValueError(("hkbGeneratorTransitionEffect", slot))
        for slot, function in ((4, 0xb1b750), (5, 0xb1b7c0), (9, 0xb1b7f0), (0x1a, 0xadc050), (0x1c, 0xb1ba40),
                               (0x20, 0xb1baa0), (0x21, 0xb1c200), (0x22, 0xb1c300),
                               (0x24, 0xb1c330), (0x25, 0xb1c3b0)):
            if pe.qword(base + 0x19e2d88 + 8 * slot) != base + function:
                raise ValueError(slot)
        if base + 0x1a0b998 not in pe.rtti_vftables("hkaInterleavedUncompressedAnimation"):
            raise ValueError("Interleaved animation table")
        if (base + 0x1a0bb88 not in pe.rtti_vftables("hkaSplineCompressedAnimation") or
                pe.qword(base + 0x1a0bb88 + 104) != base + 0xbfbaf0):
            raise ValueError("Spline extracted motion slot")
        for slot, function in ((3, 0xc4ca00), (4, 0xc4ca40), (8, 0xc4d1e0)):
            if pe.qword(base + 0x1a0bb88 + 8 * slot) != base + function:
                raise ValueError(("Spline", slot))
        for slot, function in ((3, 0xc4a170), (4, 0xc4a1b0), (8, 0xc4ab10), (10, 0xc4ab50)):
            if pe.qword(base + 0x1a0b998 + 8 * slot) != base + function:
                raise ValueError(slot)
        if (base + 0x1a0c048 not in pe.rtti_vftables("hkaDefaultAnimatedReferenceFrame") or
                pe.qword(base + 0x1a0c048 + 24) != base + 0xc512e0 or
                pe.qword(base + 0x1a0c048 + 32) != base + 0xc513c0 or
                pe.qword(base + 0x1a0b998 + 104) != base + 0xbfbaf0 or
                base + 0x1a09e38 not in pe.rtti_vftables("hkaDefaultAnimationControl") or
                pe.qword(base + 0x1a09e38 + 32) != base + 0xbf61f0 or
                pe.qword(base + 0x19e3418 + 32) != base + 0xae7b20 or
                pe.qword(base + 0x19e3418 + 56) != base + 0xae85b0 or
                pe.qword(base + 0x19e3418 + 0xd0) != base + 0xae90a0 or
                pe.qword(base + 0x19e3418 + 40) != base + 0xae8210 or
                pe.qword(base + 0x19e3418 + 0xd8) != base + 0xae9230 or
                pe.qword(base + 0x1a08ea0 + 40) != base + 0xbe1c00):
            raise ValueError("Clip update/collection slots")
        if (pe.qword(base+0x1a12bc8+24), pe.qword(base+0x1a12bc8+40)) != (base+0xc44d00, base+0xc44d30):
            raise ValueError("iState listener")
        for slot, function in enumerate((0xbb3b60, 0xbb3c80, 0xbb3da0, 0xbb3c20, 0xbb40e0, 0xbb40f0), 4):
            if pe.qword(base+0x1a03548+8*slot) != base+function:
                raise ValueError(("Cyclic", slot))
        for site, dest in ((0x6752ba, 0x10645e0), (0x7cf269, 0x10645e0), (0x6a96af, 0x10645e0),
                           (0x54c89d, 0xbd02e0), (0x54c8b5, 0xeeb7a0), (0x54c992, 0xf57d50),
                           (0x54c9d0, 0x54cad0), (0x54cbd7, 0xbaf1d0), (0x54cd38, 0xbaf1f0),
                           (0x54ca61, 0xbafa60), (0x54ca85, 0xf573e0),
                           (0xf4f46b, 0xf501f0), (0xf50296, 0xf53620), (0xf502dc, 0xf52e00),
                           (0xf57659, 0xf58a80), (0xf58b0c, 0x15a988e),
                           (0xf68ab4, 0xf5c720), (0xf57f63, 0xf5b6e0),
                           (0xbaf786, 0x15a988e), (0xbaf7a9, 0x15a988e),
                           (0x675145, 0x722110), (0x675171, 0x6d3890), (0x6751b1, 0x7ae440),
                           (0x675237, 0x78db80), (0x67528f, 0x2e6f30), (0x6752a2, 0xb97880),
                           (0x10c7d20, 0x1064a70), (0x10c7d71, 0x1065f00),
                           (0x10c7e45, 0x11033f0), (0x1103695, 0xaa7180),
                           (0x10c8307, 0x1049b50), (0x10c8578, 0x1065f00), (0x10c8595, 0xb98550),
                           (0x10c85f0, 0x11033f0), (0x10c8628, 0x1066020),
                           (0x696fae, 0x1065f50), (0x6cb36d, 0x1065f50), (0x72391a, 0x1065f50),
                           (0x10658c3, 0xb97880), (0x10658cd, 0xb98550),
                           (0x106516b, 0x10667c0), (0x1065476, 0x10660b0), (0x1065496, 0xaa46d0),
                           (0x106561a, 0x1066290), (0x106576c, 0xb97880),
                           (0x1098b35, 0xb9ddd0), (0x1065450, 0x1065d20),
                           (0x1066331, 0xaa3f40), (0x106636e, 0xaa3fe0), (0x106637d, 0xaab1a0),
                           (0x10663b2, 0xaa3fe0), (0x10663c1, 0xaab1a0), (0x1098ae4, 0xb65e30),
                           (0xaa3fee, 0xaa46d0), (0xaa3ffb, 0xaa3f40), (0xaab1b4, 0xaaae50),
                           (0xb9d767, 0xc2cf30), (0xb9efff, 0xc2cf30), (0xc2d256, 0xc2d310),
                           (0xc2d76c, 0xc2d7a0), (0xc2d74e, 0xc2da90), (0xc2d6a7, 0xc2de50),
                           (0xc2d705, 0xc2e130), (0xc2d35e, 0xc2e170),
                           (0x1098f53, 0xb9d340), (0xb9d4aa, 0xba1790), (0xb9d66c, 0xba0990),
                           (0x1097be5, 0x1067e90), (0x1097e5a, 0x1067d50), (0x1097e8f, 0x1066110),
                           (0x1098db9, 0xb9d280), (0xb9d296, 0xb9e4e0), (0xb9f66a, 0xb65eb0),
                           (0x1098d8f, 0x10dd3d0), (0x1098dc1, 0x10dd8a0), (0x1098dcc, 0x10dd460),
                           (0x10dd6b5, 0xaa26b0), (0x10dd6de, 0xce0a20), (0x10dd9fe, 0xaa2770),
                           (0x10dda5e, 0xce0980), (0x10dd504, 0xce1470), (0x10de0cc, 0xce1250),
                           (0x10dd7a5, 0x10941a0), (0x109427e, 0xaa7180), (0x10dd836, 0x10ddad0),
                           (0x10dd7f1, 0xaa3780), (0xaa37ed, 0x15a97ec),
                           (0xb44502, 0xaa71c0), (0xb44513, 0xaa71c0), (0xb44524, 0xaa71c0),
                           (0xc85a09, 0xc93f60), (0xc850c5, 0xc94b90), (0xc954fd, 0xc01870),
                           (0xc85288, 0xc93f60), (0xc853b5, 0xc94b90),
                           (0xb53699, 0xc05380), (0xb4413e, 0xaa7180), (0xb441bc, 0xaa71c0),
                           (0xb4439b, 0xaa7180), (0xc05437, 0x15a98e8), (0xc05463, 0x15a98ee),
                           (0x10de115, 0xce12e0), (0xce13d0, 0x10c1d0), (0x10c229, 0x15a97f2),
                           (0xb9efee, 0xba0990), (0xb9f465, 0xba0ae0), (0xb9f058, 0xb9ffa0),
                           (0xb9eb14, 0xb3a110), (0xb9f1da, 0xb3a110), (0x7e9969, 0x7e9810),
                           (0xb9fac9, 0xba18f0), (0xb9fc64, 0xba06a0), (0xb9fd5d, 0xba06a0),
                           (0xb9fe20, 0xba18f0), (0xb9f24e, 0xba06a0),
                           (0x1098973, 0xaa7180), (0x10989e5, 0xb9dd80), (0x1098e79, 0x6c0470),
                           (0x6899e7, 0x65c480), (0x6899fa, 0x14e68f0), (0x689be0, 0x723330),
                           (0x6893e2, 0x722110), (0x68968f, 0x6e1530), (0x6896c1, 0x806d70),
                           (0x6896ee, 0x6be2f0), (0x689c04, 0x1065c60), (0x6be40d, 0x14e68f0),
                           (0x6be564, 0x4d71a0), (0x6be56e, 0x11b70b0), (0x6be57f, 0x11b7080),
                           (0x6be5a1, 0x11b6f20), (0x6be5c5, 0x11e3a50), (0x6be6b8, 0x11e2320),
                           (0x6be83b, 0x1066290), (0x6bea43, 0x6c0470), (0x1098849, 0xaa7180),
                           (0x10988d0, 0xb9dda0), (0xb9ddb7, 0xb65eb0),
                           (0x689c78, 0x1064d20), (0x689cc6, 0x5535a0),
                           (0x689fef, 0x6740b0), (0x68a00c, 0x54abe0), (0x10ca8eb, 0x1096bd0),
                           (0x10ca8ca, 0x10542d0),
                           (0x689911, 0x66cea0), (0x6be94b, 0x66cea0), (0x66ceaf, 0x1047b20),
                           (0x66cec9, 0x1047ba0), (0x1047bcf, 0x104fb60), (0x104fc47, 0xb57710),
                           (0xb578b0, 0xb5d5a0),
                           (0xb65e99, 0xb6f9f0), (0xb65f06, 0xb6f9f0), (0xb6fb9c, 0xc03d90),
                           (0xb6626f, 0xb6f9f0),
                           (0xcc1f62, 0xcc24f0), (0xc86b10, 0xaa7200),
                           (0xc844e1, 0xc948d0), (0xc9491a, 0xc01870),
                           (0xc84c9a, 0xc94190),
                           (0xc81d69, 0xc01ac0),
                           (0xb3aa55, 0xb3af00), (0xb3bdb5, 0xb3af00), (0xb3b99e, 0xb3bea0),
                           (0xb3ba48, 0xb3bf40), (0xb3bf4e, 0xc01b60),
                           (0xc820ea, 0xc01ac0), (0xc846e1, 0xc948d0), (0xcc235f, 0xcc24f0),
                           (0xcc2ba0, 0xc95760), (0xcc2c27, 0xc95a90), (0xcc2c49, 0xc968b0),
                           (0x104ab4e, 0xc2e590), (0x104d647, 0xc2e590), (0x104d653, 0xc7b460),
                           (0xc2e599, 0xb3c790), (0xc2e5ed, 0xc2e680), (0xc2e689, 0xc79460),
                           (0xc794a9, 0xb34770), (0xb3482a, 0xb35ed0), (0xc79aea, 0xcc2ef0),
                           (0xcc2f3b, 0xaa4460), (0xcc2f5c, 0xc95760),
                           (0xcc2a53, 0xc977d0), (0xc9787a, 0xc95a90), (0xc9788e, 0xc980d0),
                           (0xc95c6c, 0xc01870), (0xc96716, 0xc97d30), (0xc97f2b, 0xcc4c40),
                           (0xc95c1d, 0xc983f0), (0xc95cd7, 0xc98d80), (0xc95d1d, 0xc981e0),
                           (0xc98f99, 0xc98fd0), (0xc98582, 0xc01870), (0xc985a0, 0xc01870),
                           (0xcc4d4c, 0xcc5310), (0xcc5376, 0xcc5600), (0xcc541f, 0xcc8d50),
                           (0xcc551a, 0xcc6280), (0xcc5539, 0xcc6130), (0xcc5565, 0xcc5f90),
                           (0xcc6016, 0xc93590), (0xcc6042, 0xcc8300), (0xc9804a, 0xc979e0),
                           (0xc97a1b, 0xc981e0), (0xc97b98, 0xc01870), (0xc98096, 0xc01870),
                           (0xcaf9b, 0xaa46c0), (0xcc55c0, 0xcc65e0), (0xcc5bc7, 0xcc6370),
                           (0xcc6210, 0xcc8be0), (0xcc6242, 0xcc8500), (0xcc8cb3, 0xcc8be0),
                           (0xb6fbb4, 0xc042b0), (0xb6fbe1, 0xc04200), (0xb6fc0a, 0xb6fdb0),
                           (0xc03f0b, 0xaa6930), (0xc03fd7, 0xaa6700), (0xc040bb, 0xaa6bf0),
                           (0x68a05a, 0x1a53d0), (0x1a5490, 0x1a3a00), (0x1a3a50, 0x227120),
                           (0x1a54bf, 0x30dd40), (0x1a54cb, 0x2bcbf0), (0x2b04df, 0x2aeef0),
                           (0x2b050b, 0x30de30), (0x2af0d8, 0x2ad1c0), (0x2af0f2, 0x2ad160),
                           (0x6770cc, 0x2f0ef0), (0x67710a, 0x722110), (0x67711d, 0x6c2c50),
                           (0x1096cf8, 0x107c870), (0x1096e86, 0xaa7180),
                           (0xb66877, 0xb4f280), (0xb66691, 0xb66d70), (0xb66e7b, 0xb66d70),
                           (0xc077c3, 0xc1ee70), (0xc07fab, 0xc10930), (0xc080af, 0xc11660),
                           (0xc093c4, 0xc11660), (0xc0975e, 0xc10f90), (0xc0ceb3, 0xc11660),
                           (0xc0a537, 0xc10cd0), (0xc0a71a, 0xc10da0),
                           (0xc0a903, 0xc10e90), (0xc0af03, 0xc10f10),
                           (0x107c545, 0x107cbd0), (0x107c587, 0x107c870), (0x107c707, 0x107c870),
                           (0x107d97b, 0x107cae0), (0x107f237, 0x107cb70),
                           (0x54ad64, 0xce25f0), (0x54af42, 0x54b280), (0x54af67, 0x107cb70),
                           (0x54b03b, 0x1096bd0), (0x54b0ad, 0x10542d0), (0x54b2ad, 0x17ebe0),
                           (0x109b2a2, 0xb98910), (0x109b2dc, 0xb98910), (0x10543ec, 0xc03870),
                           (0xc0394f, 0xc03a10), (0x105443f, 0x107c870), (0x105458d, 0xaa7180),
                           (0xc038ba, 0xaa36f0), (0xaa374f, 0x15a97ec),
                           (0x54b2f8, 0x675310), (0x1098b9c, 0xb9ddf0), (0xad565d, 0xad7f70),
                           (0x54b48c, 0x1052030), (0x105207d, 0x1052030),
                           (0x54a395, 0x54baf0), (0x54a4fc, 0x54bcd0), (0x54a659, 0x54b7b0),
                           (0x54a95e, 0x54b580), (0x54ab13, 0x54b940), (0x54ac33, 0x2f60c0),
                           (0x54a7e9, 0x54c6f0), (0x54ae22, 0x54c6f0), (0x54ae6f, 0x54b280),
                           (0x54ae90, 0x54bf10), (0x54bc4b, 0x54bf10), (0x54bc1f, 0x2f60c0),
                           (0x54c7a0, 0x54c3c0), (0x6e528b, 0x54aba0), (0x6e529b, 0x7839c0),
                           (0x689cde, 0x1c8530), (0x689d93, 0x1c8530),
                           (0x5535af, 0x555650), (0x689d2b, 0x78db80), (0x689de0, 0x78db80),
                           (0x689d89, 0x7ae440), (0x225983, 0xeb0f90),
                           (0x6b21f2, 0x7dd840), (0x7dd869, 0x675310), (0x7dd894, 0x54abe0),
                           (0x7dd8b3, 0x2f0ef0), (0x6b2248, 0x1064a70), (0x6b225b, 0x6bd530),
                           (0x6bd564, 0x685c30), (0x6bd5c4, 0x15a98ca), (0x6bd5dc, 0x38cff0),
                           (0x6b2277, 0x6797c0), (0x6b22c9, 0xccb290),
                           (0x1067f11, 0x1051d10), (0x10ca084, 0xaa71c0), (0x1068393, 0xaa7200),
                           (0x10683a7, 0xaa7200), (0x10685f3, 0x1068740),
                           (0x3fd7a6, 0x10542a0), (0x3227b4, 0x3226f0), (0x322705, 0xce2570),
                           (0x1067e51, 0x10542b0), (0x1067f3f, 0x10542b0), (0x106878d, 0x10542b0),
                           (0x1097294, 0x1063880), (0x1099a63, 0x1063880),
                           (0x1063b92, 0x15a98e8), (0x1063bb8, 0x15a98ee),
                           (0x10ca4bd, 0x10ca620), (0x10ca530, 0x10ca620),
                           (0x10ca6d9, 0x15a9936), (0x10ca674, 0x10ca760),
                           (0x11c0e31, 0x121b2e0), (0x10c8095, 0x1049b50), (0x10c81a6, 0x1065f00),
                           (0x10c864d, 0x1065f00), (0x10c7f4f, 0x1065f30), (0x7cf22d, 0x2e6f30),
                           (0xbb35fe, 0xaeca70), (0xbb361b, 0xbbd520),
                           (0xbb3be1, 0xb1b5d0), (0xbb3bf9, 0xace3f0), (0xbb3d1f, 0xb1bff0),
                           (0xbb3ce2, 0xbb44d0), (0xbb3ddd, 0xbb44d0), (0xbb442c, 0xb1bab0),
                           (0xce09d2, 0x15a97f2), (0xce0bf1, 0x15a97f2),
                           (0xc44e14, 0xbafcf0), (0xc44eb3, 0xaf3bd0), (0xc44eca, 0xaf3b90),
                           (0xbe538f, 0xaf4a30), (0xbe53ab, 0xaf3bd0), (0xbb2d28, 0xace3b0),
                           (0xbb2d41, 0xbb2d60), (0xbb2dd0, 0xace660),
                           (0xc44d23, 0xbca490), (0xc44d53, 0xbca620), (0xbca5f5, 0xbd69e0),
                           (0xbca77e, 0xbd69e0), (0xaf9548, 0xaf3f80), (0xaf9598, 0xaf4120),
                           (0xb01e17, 0xb21d20), (0xb22765, 0xb236f0), (0xb22b54, 0xb23790),
                           (0xae8355, 0xaea1b0), (0xae83aa, 0xaea3c0), (0xaea235, 0xaea5c0),
                           (0xae841b, 0xae9b60), (0xae8485, 0xae9d30), (0xae9bcd, 0xae9f10),
                           (0xc5139b, 0xaa46d0), (0xaa46f3, 0x15a98ee), (0xaa4705, 0x15a98e8),
                           (0xb173a3, 0xb29250), (0xb29496, 0xaa46d0),
                           (0xbc1801, 0xbcfbc0), (0xbcfbe2, 0xbdfcb0), (0xbdfcf1, 0xc43270),
                           (0xc43411, 0xc436b0), (0xc4393b, 0xb236f0), (0xc439fc, 0xc436b0),
                           (0xc438ee, 0xadd660), (0xc43e20, 0xadda60), (0xc43f33, 0xc436b0),
                           (0xc444de, 0xad7280), (0xc44592, 0xc436b0), (0xc44485, 0xc436b0),
                           (0xb034e9, 0xb03970), (0xb0351a, 0xb03970), (0xb0385f, 0xaa6960),
                           (0xb0194a, 0xb027f0), (0xb02822, 0xb028e0), (0xb02997, 0xb02d20),
                           (0xb02867, 0xb236f0), (0xb1b90f, 0xb002f0),
                           (0xb01a8a, 0xb027f0), (0xb0209f, 0xb236f0), (0xb021d0, 0xadc520),
                           (0xb021e5, 0xadc8d0), (0xb02206, 0xacdfe0), (0xb02371, 0xaa5f70),
                           (0xace12f, 0xadc520), (0xace143, 0xadc8d0),
                           (0xb1bad5, 0xb00220), (0xb002d0, 0xace230), (0xae92af, 0xaeb420),
                           (0xb1c9dd, 0xb1d080), (0xb1ca13, 0xb29ef0), (0xb1ced7, 0xace230),
                           (0xb1cf9e, 0xacdfe0), (0xb1d0d5, 0xb00220), (0xb29e92, 0xaed200),
                           (0xb03de6, 0xaeca70), (0xb03e71, 0xaeef80), (0xb137fe, 0xaeef80),
                           (0xb0a1e2, 0xace660), (0xb0a955, 0xb27890), (0xb278f6, 0xb27910), (0xafee82, 0xad2300),
                           (0xb0a6f8, 0xb0a580), (0xb0a739, 0xb27910), (0xb0a77f, 0xb27910),
                           (0xb0ad08, 0xaa5f70), (0xb0c18c, 0xa9ddf0), (0xa9e720, 0xa9ec70),
                           (0xb0d574, 0xa9dd40), (0xa9e219, 0xaa0a10), (0xa9e2f4, 0x3fa250),
                           (0xb0ba72, 0xb0d360), (0xb0c563, 0xaa4ee0), (0xb0b9ed, 0xaf0820),
                           (0xb0c055, 0xb0d600), (0xb0d781, 0x3fa250), (0xb0da03, 0xaa46d0),
                           (0xb0bf0a, 0xb0db30), (0xb0dbab, 0xb0de50), (0xb0eae2, 0xb0ec40),
                           (0xb0ee11, 0xbf8230), (0xb0effc, 0xbf73a0), (0xb0ee49, 0xb0f570),
                           (0xb0e130, 0xb0f310), (0xb0e2b6, 0x3fa250), (0xb0e714, 0x3fa250),
                           (0xb0e5c9, 0xad7f70), (0xb0ddd6, 0xaa46d0), (0xb0ddf4, 0xaa2410),
                           (0xaf2779, 0xaf88c0), (0xaf8af3, 0xaf7730), (0xaf2974, 0xaf7730),
                           (0xaf2612, 0xaf8d30), (0xaf2629, 0xaf7e60), (0xaf27cd, 0xaf7c00), (0xaf7ce0, 0xaf71c0),
                           (0xaf8e4b, 0xaf9070), (0xaf5b56, 0xaf5610), (0xaf5c77, 0xaf9070),
                           (0xaf568e, 0xaf5390), (0xaf56bd, 0xaf5390),
                           (0xaf2637, 0xaf8b20), (0xaf7351, 0xaf8b20), (0xaf8b53, 0xaf0420),
                           (0xaf9548, 0xaf3f80), (0xaf9598, 0xaf4120), (0xaf7ec5, 0xaf83e0),
                           (0xc41864, 0xadae70), (0xadaefc, 0xacd4b0), (0xadaf2f, 0xacd4b0),
                           (0xacd5bd, 0xacfc70), (0xacfd55, 0xaa6960), (0xacbdd1, 0xad0ea0), (0xacbfbc, 0xadba30),
                           (0xacc04e, 0xadba30), (0xacfe2e, 0xacfe90),
                           (0xace9ca, 0xaef720), (0xacea47, 0xaa6a60), (0xad09b6, 0xaa6a60),
                           (0xacff3b, 0xaa6960), (0xacffd2, 0xad01b0), (0xad0228, 0xaf4a30),
                           (0xad014f, 0xad01b0), (0xad0ba8, 0xad1fc0), (0xad0362, 0xaf4a70),
                           (0xaf4ae8, 0xaf56f0), (0xaf4b2c, 0xaf56f0), (0xaf4d93, 0xaf71c0),
                           (0xadba87, 0xaff450), (0xadbacc, 0xaff450), (0xaff654, 0xb1ecb0),
                           (0xb1edfb, 0xb1f120), (0xb1efa2, 0xb1f540),
                           (0xcd282, 0xab1660), (0xcd7d7, 0xab1660), (0xaffba5, 0xaeff80),
                           (0xaf0083, 0xaa5920), (0xb1f07b, 0xaa58f0), (0xb1f091, 0xaa2870),
                           (0xaf130d, 0xadba30), (0xaf133c, 0xadba30), (0xb2a21e, 0xadba30),
                           (0xbdedef, 0xaccb40), (0xaccb92, 0xacf070), (0xaf1183, 0xace3f0),
                           (0xb137a8, 0xb13400), (0xb13415, 0xadbd30), (0xb09c0e, 0xb09a60),
                           (0xb09a70, 0xb07380), (0xb07390, 0xadbd30), (0xb2a24b, 0xace5d0),
                           (0xbb722e, 0xbb7340), (0xbb76ce, 0xbb7720), (0xbb71d9, 0xbb72f0),
                           (0xbb7d0e, 0xbb7d70), (0xbb7d85, 0xadbd30), (0xbb7a44, 0xacb130),
                           (0xbb7b20, 0xacb130), (0xbb7c0b, 0xacb130),
                           (0xc417a0, 0xacd1d0), (0xacd3f4, 0xacf480), (0xacf984, 0xadba30),
                           (0xb03e71, 0xaeef80), (0xaef019, 0xadba30), (0xaef0c8, 0xadba30),
                           (0xb0719e, 0xb07090), (0xb071f3, 0xb277c0), (0xb137fe, 0xaeef80),
                           (0xb19518, 0xbf2560), (0xb196de, 0xb19440), (0xb19763, 0xb297b0),
                           (0xb2982f, 0xaece40), (0xb29a82, 0xaa46d0),
                           (0xb04498, 0xbf5460), (0xb0473b, 0xbf5550), (0xb04871, 0xb04d20),
                           (0xb046a2, 0xbf1250), (0xb04702, 0xbf1250), (0xb04726, 0xbecaa0),
                           (0xb044d6, 0xad8310), (0xb04537, 0xaccb40), (0xb0454e, 0xacd180),
                           (0xb04558, 0xacd630), (0xb0458d, 0xacb3d0), (0xb045ec, 0xacd1d0),
                           (0xacd437, 0xacdd80), (0xacde51, 0xaece40),
                           (0xb04220, 0xb01500), (0xb01619, 0xb01230), (0xb04cd7, 0xacdfe0),
                           (0xb1670d, 0xb28c00), (0xb1715d, 0xb289d0), (0xb16e33, 0xb283f0),
                           (0xb28b51, 0xaec1b0), (0xb2890a, 0xaec1b0), (0xaec22f, 0xaedb80),
                           (0xaedc4c, 0xaa5fe0), (0xaa5fe3, 0x15a9804),
                           (0xb28e25, 0xb29180), (0xb28efa, 0xaec290), (0xaec30f, 0xaee3b0),
                           (0xb101df, 0xad8670), (0xb10257, 0xbecaa0), (0xb102b5, 0xbf4090),
                           (0xad86d0, 0xad8530), (0xad85e9, 0xad8720), (0xad85fc, 0xbf1250),
                           (0xad8810, 0xad8720), (0xad8766, 0xaecd20), (0xbba249, 0xad87b0),
                           (0xbbf4a9, 0xaa5f70), (0xb0bc6f, 0xad87b0), (0xb0d2ea, 0xad84b0),
                           (0xb1033d, 0xbf5460), (0xb10362, 0xbf55d0), (0xb105f1, 0xaefc50),
                           (0x7dcb6d, 0xbb2500), (0x7dcb80, 0xbb26c0),
                           (0xbb2635, 0xb4aea0), (0xbb2730, 0xb4af40),
                           (0xbf5601, 0xbf57d0), (0xbf5611, 0xbf57d0), (0xaefdcf, 0x15a98fa),
                           (0xaefeb3, 0xaa46d0),
                           (0xad83ae, 0xaeca80), (0xad83e8, 0xaecbb0),
                           (0xbf1263, 0xbf17b0), (0xbecf3c, 0xbf2560), (0xbed109, 0xbef780),
                           (0xbed11a, 0x3fa250), (0xbed5f1, 0xbf2340),
                           (0xb048b8, 0xb04d20), (0xb048d5, 0xb01990), (0xb04d7d, 0xac6cb0),
                           (0xb04e30, 0xbf4090), (0xb04e93, 0xac9010), (0xb04ea9, 0xbf54a0),
                           (0xbf54b5, 0xbf57d0), (0xbf54c3, 0xbf5a40), (0xbf5a04, 0xaa4730),
                           (0xbf5569, 0xbf57d0), (0xbf5577, 0xbf5a40), (0xbf5bf2, 0xaa4730),
                           (0xbb82fe, 0xbb8370), (0xbb8380, 0xadbd30), (0xbb8340, 0xbbea80),
                           (0xbb80f0, 0xadbd30),
                           (0x549996, 0x552760), (0x552a73, 0x107cb70), (0xbb8b1d, 0xad87b0),
                           (0xbb8dd9, 0xaa7390), (0xbb9041, 0xaa7430), (0xbb905d, 0xaa7430),
                           (0xbb91a8, 0xbbea80), (0xbb9206, 0xbf2560), (0xbb93a7, 0xaa46d0),
                           (0xbb9776, 0xad84b0),
                           (0xbbba0e, 0xbbbae0), (0xbbbaf0, 0xadbd30), (0xbdd8d4, 0xbddec0),
                           (0xbddee0, 0xce25f0), (0xbddb21, 0xbde200),
                           (0xacfe4a, 0xb29f40), (0xb2a15a, 0xaef940), (0xaefa10, 0xaf10b0),
                           (0xad1091, 0xadc520), (0xad10e2, 0xadc8d0),
                           (0xb26854, 0xb264a0), (0xb268c8, 0xadc6b0), (0xb26d97, 0xadc8d0),
                           (0xadc819, 0xadc520), (0xb1be7a, 0xacdfe0), (0xae8e55, 0xaea620),
                           (0xb1b788, 0xb00310), (0xb0038a, 0xacaf10), (0xacc1c2, 0xb29f40),
                           (0xb1bfa6, 0xacdfe0), (0xae9118, 0xaea5c0), (0xae912e, 0xaea620),
                           (0xae7d00, 0xbf5ca0), (0xae818e, 0xaeb420), (0xaeb4d0, 0xaea620),
                           (0xae9f49, 0xae9710), (0xaea629, 0xae9710), (0xaea2be, 0xae9710),
                           (0xae8325, 0xaeb5c0), (0xaeb5d2, 0xaea5c0),
                           (0xae9c37, 0xae9f10), (0xae9ce0, 0xae9f10), (0xaeb48d, 0xae9710),
                           (0xae9262, 0xaea620), (0xae92af, 0xaeb420), (0xae932b, 0xae9710),
                           (0xaea5c9, 0xae9710), (0xaea235, 0xaea5c0), (0xae8de0, 0xaea5c0),
                           (0xaea6b4, 0xae9710),
                           (0xaeb50c, 0xae9710), (0xae9c63, 0xaea5c0), (0xae9c8d, 0xae9f10),
                           (0xaeb1cb, 0xaffeb0), (0xafff13, 0xbfbdd0), (0xafff3d, 0xbfc6e0),
                           (0xafff5c, 0xbfc170), (0xbfc37d, 0xbfc410), (0xbfc601, 0xbfcee0),
                           (0xb1d7ff, 0xbfc700), (0xb1d82a, 0xbfbf80), (0xbfbfaf, 0xbfcec0),
                           (0xaea554, 0xaffeb0), (0xaea55f, 0xbfbf60), (0xbfbf66, 0xbfbf80),
                           (0xae9cb1, 0xaea5c0), (0xaea316, 0xae9710),
                           (0xae7d76, 0xae7370), (0xae7e1c, 0xae9710), (0xae7fe3, 0xae9760),
                           (0xaeb59b, 0xaea660), (0xae8694, 0xbfd590),
                           (0xaf2943, 0xaf7a40), (0xaf7a5b, 0xaf8850), (0xaf7a7b, 0xaf7a90),
                           (0xaf7b1b, 0xaf51f0), (0xaf7b81, 0xaf5a90), (0xaf7ba4, 0xaf6700),
                           (0xaf5e4d, 0xaf56f0), (0xaf5e96, 0xaf56f0), (0xaf7091, 0xaf71c0),
                           (0xaf7ce0, 0xaf71c0), (0xaf7418, 0xaf7730), (0xaf76e9, 0xaf7e60),
                           (0xaf5ac1, 0xaf8b90), (0xaf72b0, 0xaf8b90), (0xaf72c4, 0xace3f0),
                           (0xaf7334, 0xaf4a30), (0xaf7f9d, 0xaf8bc0), (0xaf7fea, 0xaf9570),
                           (0xace82b, 0xad03a0), (0xad0c77, 0xad03a0), (0xad06af, 0xaa6a60),
                           (0xb0114d, 0xb1f920), (0xb1fa17, 0xb21150), (0xb00f40, 0xb206b0),
                           (0xb20df1, 0xb21b70), (0xb01074, 0xab5b10),
                           (0xb0869d, 0xb08c90), (0xb086be, 0xb1f920),
                           (0xb081fa, 0xb206b0), (0xb08224, 0xb08f90),
                           (0xaf14a9, 0xaa6960), (0xb13764, 0xaa26b0),
                           (0xb08ace, 0xb08040), (0xb080cc, 0xb07d60),
                           (0xb07ed0, 0xaa7740),
                           (0xae8b78, 0xaeab00), (0xae8bb1, 0xbf06e0), (0xaeb324, 0xb1d750),
                           (0xae8bfc, 0xaece40), (0xaecea5, 0xaecd20),
                           (0x7aabe0, 0x6aded0), (0x7aac64, 0x6aded0), (0x7ab0ba, 0x6aded0),
                           (0x1231a3c, 0x11d66f0), (0x1231e27, 0xedf800), (0x1231fbf, 0x3059a0),
                           (0x1232422, 0xedbdc0), (0x12325f2, 0x3059a0), (0x123276a, 0x3059a0),
                           (0x67c4a1, 0x687c20), (0x67c4d5, 0x722110),
                           (0x67c6f5, 0x723350), (0x67c77e, 0x120e310), (0x67ce07, 0x6740b0),
                           (0x67c615, 0x2e6f30), (0x67c631, 0x723350), (0x6b61dc, 0x7219f0),
                           (0x6b61ef, 0xbec140), (0x6b62af, 0xbec1a0), (0xbec160, 0xbec540),
                           (0xbec1c0, 0xbec3d0), (0xbec608, 0xbec7e0), (0xbec616, 0xbec1d0),
                           (0xbec68a, 0xbd3350), (0xbec516, 0xbd3420), (0xbca02c, 0xbdf360),
                           (0x6b1b20, 0xedf800), (0x6b1d4a, 0x7023e0), (0x6b1d6a, 0x7024f0),
                           (0x6b1d82, 0x702430), (0x6b1d8f, 0x702470), (0x67c572, 0x1544f0),
                           (0x67c813, 0x7023c0), (0x67c83f, 0x7024d0), (0x67c906, 0x6c2d40),
                           (0x67c929, 0x120e4f0), (0x67c968, 0x120e560), (0x67d0e2, 0x15a8050),
                           (0xbcc81a, 0xbcae00), (0xbccd1e, 0xbcb640), (0xbcb73a, 0x2fbdf0),
                           (0xbcf13d, 0xbcae00), (0xbcf187, 0xac6f60), (0xbcf196, 0xbd9ad0),
                           (0xbcf1a9, 0x104fa60), (0xbcf512, 0xbcae00), (0xbcb5e3, 0xbcae00),
                           (0xbd9b16, 0x199fa0), (0xbd9c07, 0xce0a20), (0x104fb24, 0xce0a20),
                           (0xbc98a5, 0xbca840), (0xbc98d9, 0xbca840), (0xbc998d, 0xbcab40),
                           (0xbc99de, 0xbcab40), (0xbc9a3e, 0xce0ed0), (0xce0e43, 0x10c1d0),
                           (0x104b121, 0xce3250), (0x104b2e3, 0xce3250), (0x104b3e8, 0xce32d0),
                           (0x104af67, 0xb5b3b0), (0x104af83, 0xb5b220), (0x104af8b, 0xb5b1e0),
                           (0x104af93, 0xb5b230), (0x104afc3, 0xb5b3c0), (0x104b051, 0xb5b0b0),
                           (0x104b10f, 0xb5b230), (0xb6d0a9, 0xb6e8a0), (0x10d5ac2, 0xb6e8a0),
                           (0xb6e5a5, 0xb838a0), (0xb842ff, 0xaa3f40), (0xb84550, 0xc01f50),
                           (0xb83d09, 0xaa7180), (0xb84023, 0xaa3f40), (0xb840c3, 0xaa7180),
                           (0xb6ce7c, 0xb6e1b0), (0xb6e281, 0xb58080), (0xb6e326, 0xb6e800),
                           (0xb5b0cd, 0xb7c220), (0xb6e2a1, 0xb58b00), (0xb6e2b3, 0xb7c320),
                           (0xb7c349, 0xb58080), (0xb7c411, 0xb7b970), (0xb7c44f, 0xb58080),
                           (0xb7c3af, 0xb608c0), (0xb7c3bc, 0xb58080), (0xb7b9e5, 0xb7be60),
                           (0xb6cd94, 0xb7c4a0), (0xb7c4e6, 0xc1eca0), (0xb7c4ee, 0xb7c510),
                           (0xb6e5bf, 0xb67210), (0xb8928b, 0xb67210), (0x104b238, 0xb4aff0), (0x104b27a, 0xb4aff0),
                           (0xb6df23, 0xb6d390), (0xb6d78c, 0xc03d90), (0xb6d7d7, 0xc042b0),
                           (0xb4cf0e, 0xb4dcd0), (0xb6d7df, 0xabfb50), (0xb6d801, 0xc1eca0),
                           (0xb6df68, 0xb5c3e0), (0xb6e12c, 0xb5c3e0),
                           (0xb6d8f7, 0xc04200), (0xb6e01c, 0xc066e0), (0xb6e02b, 0xc066e0),
                           (0xb5448e, 0xb35320), (0xb7b50b, 0xc07010), (0xb7ed9c, 0xb5eea0),
                           (0xb5eecf, 0xb5c280), (0xb7f6bb, 0xaa26b0), (0xb7f6e8, 0xaa3780),
                           (0xb7f9fa, 0xb809d0), (0xb7fa30, 0xb80560), (0xb7faba, 0xb5eea0),
                           (0xb5c287, 0xb7f4e0), (0xb5c3f1, 0xb7f9c0), (0xb7f8fa, 0xaa26b0),
                           (0xb7fb7d, 0xb4d3f0), (0xb7fe2c, 0xb56fd0), (0xb7fea5, 0xb4dcd0),
                           (0xb4d436, 0xb60eb0), (0xb4d447, 0xb6a420), (0xb4d454, 0xb68560),
                           (0xb613ed, 0xb61450), (0xb6140a, 0xb56fd0), (0xb6152f, 0xaa2770),
                           (0xb61744, 0xb66f80), (0xb61759, 0xb4f650), (0xb61819, 0xb4b670),
                           (0xb4f668, 0xb4f6a0), (0xb66f8c, 0xb4f3d0),
                           (0xb80126, 0xaa2770), (0xb80139, 0xb7f9c0), (0xb8016a, 0xb809d0),
                           (0xb7fac2, 0xaa2770), (0xb5efc7, 0xc05aa0), (0xb5efd4, 0xc05aa0),
                           (0xc05afe, 0xc06f60), (0xc05be7, 0xc07540), (0xb5f184, 0xb7c160),
                           (0xb5f27f, 0xb61f30), (0xb7c19f, 0xb7bb50),
                           (0xb5f0a6, 0xaa36f0), (0xb5f265, 0xaa3780), (0xb61efd, 0xaa3780),
                           (0xb58090, 0xb61b50), (0xb61b7c, 0xb61fa0),
                           (0xb5ed6a, 0xb869c0), (0xb5ee27, 0xc02dc0), (0xc02f5c, 0xaa3f40),
                           (0xb5eba5, 0xc02fc0), (0xb5ec27, 0xb7f270), (0xb5ec41, 0xb6b930),
                           (0xb7f2fd, 0xc07140), (0xb7f36c, 0xc07140),
                           (0xb4b03b, 0xb61ea0), (0xbf4505, 0xb4aff0), (0xbf4528, 0xb4aff0),
                           (0xbf496e, 0xb4aff0), (0xbf4b5c, 0xb4aff0),
                           (0xc45691, 0xb4aff0), (0xc4598c, 0xb4aff0),
                           (0xb6e65b, 0xb61da0), (0xb61cde, 0xb5eae0), (0xb61ce5, 0xb5ed40),
                           (0xb61d12, 0xb62160), (0xb5ec83, 0xb62160),
                           (0xb61d30, 0xb5eef0), (0xb61d53, 0xb62160),
                           (0xb5eca0, 0xb5eef0), (0xb5eccc, 0xb62160),
                           (0xb5ef92, 0xb5eae0),
                           (0xb80ade, 0xb60870), (0xb608a3, 0xb608c0), (0xb60900, 0xb5f3d0),
                           (0xb80b2d, 0xb80d60), (0xb80e6c, 0xb7f270),
                           (0xb5f465, 0xc12570), (0xb5f471, 0xb7be60), (0xb5f4a8, 0xc126f0),
                           (0xb5f671, 0xc12900), (0xb5fa3e, 0xc12900),
                           (0xb7beda, 0xc125b0), (0xb7bf75, 0xc125b0), (0xb7c063, 0xc125b0),
                           (0xb5fe80, 0xc12aa0), (0xb5ff62, 0xb7ba70), (0xb6095b, 0xb61da0),
                           (0xb603d9, 0xc06f60), (0xb603e4, 0xc06de0), (0xb60562, 0xc06f60),
                           (0xb7ee5a, 0xc055d0), (0xb7eedd, 0xc056d0), (0xc0570b, 0xc07630),
                           (0xb7ef7a, 0xb7f030), (0xb7efc1, 0xc058e0),
                           (0xb7d92a, 0xb6cb10), (0xb7e09f, 0xb7d2c0), (0xb7d30c, 0xb63740),
                           (0xb6375d, 0xb82400), (0xb6e01c, 0xc066e0), (0xb6e02b, 0xc066e0),
                           (0xb5e910, 0xb82800), (0xb5e91b, 0xb6a9a0), (0xb82ab9, 0xb83330),
                           (0xb83390, 0xc01fc0), (0xc02012, 0x15a97ec), (0xb82c75, 0xaa3780),
                           (0xb833b2, 0xaaa8b0), (0xb833c6, 0xaaa8b0),
                           (0xc2e791, 0xc90140), (0xc2f3c2, 0xc95760), (0xc2f9b2, 0xc9a310),
                           (0xc060f6, 0xc023c0), (0xc06116, 0xc023c0), (0xc0250c, 0xaa3f40),
                           (0xc06195, 0xaa4460), (0xc2f8fa, 0xc95a90), (0xc2f90e, 0xc980d0),
                           (0xc2f53b, 0xc9b230), (0xc2f55f, 0xc9a890),
                           (0xc9b780, 0xc02580), (0xc9b79a, 0xc02580), (0xc9b7dc, 0xc95a90),
                           (0xc9ba6a, 0xc02580), (0xc9ba8a, 0xc02580), (0xc9bacf, 0xc95a90),
                           (0xc9bc21, 0xc987d0), (0xc9bced, 0xaa71c0), (0xc9bcfe, 0xaa7180),
                           (0xc9c373, 0xc9c970), (0xc9c3d7, 0xc980d0), (0xc9c52f, 0xc980d0),
                           (0xc9b6f0, 0xc9ae20), (0xc9aecb, 0xc9c590), (0xc9b09c, 0xc9c760),
                           (0xc9c880, 0xc9c590), (0xc9c5cd, 0xc02580), (0xc9c5e5, 0xc02580),
                           (0xb7da30, 0xb7e370), (0xb7dac3, 0xb6c830),
                           (0xb7dadb, 0xb68ab0), (0xb7daf2, 0xb68ab0),
                           (0xc9a905, 0xc977d0), (0xc9aa6c, 0xc99170), (0xc9acea, 0xc99eb0),
                           (0xc2f9b2, 0xc9a310), (0xc9a92f, 0xc9a310), (0xc9ac42, 0xc99320),
                           (0xc99e53, 0xc9a740), (0xc2f7db, 0xc99320),
                           (0xc99ef2, 0xc9a3a0), (0xc99f4b, 0xc9a740),
                           (0xc9ad92, 0xc9a2a0), (0xc9a303, 0xc9a740),
                           (0xb6e639, 0xb889c0), (0xb88cf1, 0xb85200), (0xb89270, 0xb860f0),
                           (0xb892a1, 0xb6c6b0), (0xb6cfba, 0xb5c350), (0xb5c38f, 0xb6ac60),
                           (0x104b08f, 0xb6ac60), (0x10d4375, 0xb5c350),
                           (0x10d5b11, 0x10d6020), (0x10d62dc, 0x10d6d90),
                           (0x11075e8, 0x1107730), (0x10d7192, 0xb5b3c0), (0x10d71c9, 0x10d9d10),
                           (0x10d733a, 0xb894b0), (0x10d744a, 0x10d7a70), (0x10d7458, 0xb89650),
                           (0x10d7bbb, 0xc023c0), (0x10d7c0a, 0xc023c0), (0x10d7d64, 0xb89660),
                           (0x10d7e7d, 0x10d8b10), (0x10d8434, 0xc02bd0), (0x10d8459, 0xb8a530),
                           (0xb8a63f, 0xb860f0), (0xb8a65f, 0xb67210), (0x10d8469, 0x10d9820),
                           (0x10d848e, 0xb7f200), (0x10d76f1, 0x10d4790),
                           (0x10d7588, 0xaa28b0), (0x10d76b3, 0xaa2770), (0x10d7736, 0xaa29b0),
                           (0x10d8c13, 0x10d95f0), (0x10d962e, 0xc03870),
                           (0x10d8c84, 0x10d7820), (0x10d7982, 0xc05d80), (0x10d79cb, 0x10d5be0),
                           (0x10d7eb9, 0xb8a6f0), (0x10d7f31, 0xb89cb0), (0xb89ee3, 0xb8d310),
                           (0xb65bad, 0xaa4190), (0xb89f2f, 0xc1f070), (0x10d7f14, 0xb89660),
                           (0xb89f22, 0xc243c0), (0x10d807c, 0xb8a470), (0x10d8144, 0xb8a470),
                           (0xb8a4fe, 0xc1ab60),
                           (0x10d817e, 0x10d9270), (0x10d81a4, 0x10d9310), (0x10d81e1, 0xc1ab60),
                           (0x10d81ee, 0x10d9270), (0x10d8214, 0x10d9310), (0x10d82c8, 0x10d9310),
                           (0x10d9390, 0x1106e90), (0x10d93b5, 0x10d8a10),
                           (0x10d7e96, 0xb8a6b0), (0x10d8236, 0x10d94d0), (0x10d82fb, 0x10d94d0),
                           (0x10d9535, 0xc02bd0), (0x10d9595, 0xb5b3c0),
                           (0x10d7e30, 0x10d8690), (0x10d8059, 0x10d9100), (0x10d806d, 0x10d91b0),
                           (0x10d888a, 0x1106e90), (0x10d88b0, 0x10d8a10), (0x10d96c9, 0xc023c0),
                           (0x10d8ea8, 0xc023c0), (0x10d901b, 0xc023c0), (0x10d9071, 0x10d9990),
                           (0x10d9099, 0x10d9b50),
                           (0x10d431d, 0x10d59b0), (0x10d6e6a, 0xc02dc0), (0x10d6e79, 0xb7f200),
                           (0x10d5c0f, 0xaa6e90), (0x10d5c20, 0xaaf000), (0x10d5c5b, 0xaaeed0),
                           (0x10d5a45, 0xb6dcb0), (0xb6dcc3, 0xb57a30), (0x10d574c, 0x10d4790),
                           (0xb57b21, 0xb56fd0), (0xb57b71, 0xb56fd0), (0xb572e4, 0xc03d90),
                           (0xb5721d, 0xc03980), (0xb57362, 0xc03980),
                           (0xb5752c, 0xc05c10), (0xb5754a, 0xc04200),
                           (0xb6cf3a, 0xb6dcb0), (0xb6d00c, 0xb6b7c0), (0xb6ddd7, 0xb6b7c0),
                           (0x10d43c2, 0xb6b4c0),
                           (0x10d57f9, 0x10d5280), (0x10d53f5, 0xc05d80), (0x10d5449, 0x10d5be0),
                           (0x10d578b, 0xb5c3e0), (0x10d58b9, 0xb5c3e0),
                           (0x10d49c9, 0xb67210), (0x10d4baf, 0xc03d90),
                           (0x10d4ca7, 0xc042b0), (0x10d4dd1, 0xc04200),
                           (0xb7f23e, 0xc07070), (0xb7db90, 0xb6c9a0), (0xb7dba7, 0xb68c30),
                           (0xb7dbbe, 0xb68c30), (0x10d6522, 0xc03870), (0x10d65f7, 0xc05d80),
                           (0x10d664c, 0x10d5be0), (0x10d6666, 0xaa6960), (0x10d6673, 0xaa26b0),
                           (0x10d668c, 0xaa6a60), (0x10d6932, 0xc03970), (0x10d6a68, 0xaa2770),
                           (0x10d6abd, 0xaa6680), (0x10d6b4d, 0xc05d80),
                           (0xb7dc60, 0xb6b0a0), (0xb7dc7b, 0xb68940), (0xb7dc9a, 0xb68940),
                           (0xb86554, 0xaa3f40), (0xb86611, 0xaa7180), (0xb868ed, 0xc01f50),
                           (0xb891ad, 0xc12e20),
                           (0xb88f96, 0xc1f070), (0xb89132, 0xc1f070), (0xb89242, 0xc263a0),
                           (0xb88f88, 0xc243c0), (0xb89125, 0xc243c0),
                           (0xb88e08, 0xb8d310), (0xb8d475, 0xb53110), (0xb8d4f4, 0xb6b0a0),
                           (0xb8d62f, 0xb8ac70), (0xb8af35, 0xc27690), (0xb8af52, 0xc27ce0),
                           (0xb6f3d6, 0xb8a870), (0xb6f40d, 0xb6c6b0), (0xb6954f, 0xaaaeb0),
                           (0xb8ab42, 0xc27690), (0xb8ab5b, 0xc27ce0), (0xb8abaf, 0xc27ab0), (0xb8abc8, 0xc27ab0),
                           (0xb8d663, 0xb6c6b0),
                           (0xb8cff4, 0xb704c0), (0xb8cfd7, 0xb70590), (0xb8cfba, 0xb708d0),
                           (0xb8cf9d, 0xb70700), (0xb8d148, 0xb707f0), (0xb8d167, 0xb70910),
                           (0xb8d186, 0xb706f0), (0xb8d1a5, 0xb70500), (0xb70618, 0xaab1e0),
                           (0xb70632, 0xaaaf50), (0xb70644, 0xaaae50), (0xb70687, 0xaaaeb0), (0xb70697, 0xaaae50),
                           (0xc27d37, 0xc27ab0), (0xc28003, 0xc27bc0),
                           (0xb7d1d9, 0xb8d230), (0xb7d44a, 0xb8cd10), (0xb7d481, 0xb7e370),
                           (0xb7e3ca, 0xaa4190), (0xb8cd50, 0xb8c8b0), (0xb8ce9b, 0xb8d890),
                           (0xb8d8db, 0xaa3780), (0xb8cab5, 0xb8cc40), (0xb7def9, 0xb8cc40),
                           (0xb7d7ff, 0xb7d010), (0xb7d092, 0xb7e2b0), (0xb7d0c9, 0xb8c9b0),
                           (0xb7d59b, 0xb6c830), (0xb7d5b2, 0xb68ab0), (0xb7d5c8, 0xb68ab0),
                           (0xb7d7c1, 0xb6c9a0), (0xb7d7d8, 0xb68c30), (0xb7d7ef, 0xb68c30),
                           (0xb7d92a, 0xb6cb10), (0xb7d942, 0xb68db0), (0xb7d961, 0xb68db0),
                           (0xb8d512, 0xb68940), (0xb8d530, 0xb68940), (0xb8d7ff, 0xb6b0a0),
                           (0xb8d81d, 0xb68940), (0xb8d83b, 0xb68940),
                           (0xc1fbbf, 0xc23a40), (0xc1fcaa, 0xc23a40), (0xc2043e, 0xc23d10),
                           (0xb64438, 0xb64db0), (0xc2055d, 0xaabb90), (0xc1fe91, 0xaabb90),
                           (0xc206eb, 0xc25bc0),
                           (0xc1f5e5, 0xc22d10),
                           (0xb64ea8, 0xb65a60), (0xc207fb, 0xaabb20), (0xc20bdb, 0xc25bc0),
                           (0xc209a2, 0xaabb90), (0xc20ab3, 0xaabb90), (0xc20293, 0xaabb90), (0xc1ffe8, 0xaabb90),
                           (0xbca9bf, 0xbda2c0), (0xbca9d2, 0xbda2c0), (0xbca9ee, 0xac8590),
                           (0xbcaa79, 0xbccd60), (0xbcaa96, 0xac6fb0), (0xbcac1f, 0xbccd60),
                           (0xbcac3a, 0xaeca70), (0xbcaccb, 0xac8b80), (0xbcad2e, 0xbcb640),
                           (0xbcadc5, 0xbdfa20),
                           (0xac7061, 0xaca320), (0xac77f7, 0xad7d00), (0xac7809, 0xaa5f70),
                           (0xac85ff, 0xaca320), (0xac887a, 0xaca320), (0xac88d8, 0xaa6960),
                           (0xac88f4, 0xb4d3f0), (0xb4d428, 0xb5c280), (0xac89bc, 0xb642c0), (0xac8a40, 0xb642c0),
                           (0xac8a6e, 0xb64290), (0xb642ce, 0xb83270),
                           (0xac80ad, 0xac90e0), (0xac91eb, 0xb65860), (0xac9202, 0xb65880),
                           (0xac9211, 0xb65860), (0xac9224, 0xb65880), (0xac922c, 0xb65830),
                           (0xac923d, 0xac9310), (0xac9245, 0xb65800), (0xac9256, 0xac9310),
                           (0xac925e, 0xb657e0), (0xac927f, 0xb64c60), (0xac9298, 0xb64c60),
                           (0xac92ad, 0xac9310),
                           (0xac7884, 0xaca320), (0xac7c6c, 0xad87b0), (0xad8810, 0xad8720),
                           (0xac7cd9, 0xac9350), (0xac9428, 0xbf1250), (0xac943b, 0xbf1250),
                           (0xac9455, 0xbecaa0), (0xac946c, 0xbf1410), (0xac7d40, 0xac9010),
                           (0xac80d0, 0xbf07e0), (0xbf086a, 0xb65860), (0xbf0880, 0xaa3f40),
                           (0xbf088d, 0xb657a0),
                           (0xbf08ad, 0xaa4730), (0xbf08bb, 0xaa4730), (0xbf09d2, 0xaa4d50),
                           (0xaa4d8a, 0xaa4a50), (0xaa4c36, 0xaa46d0), (0xaa4c79, 0x15a98fa),
                           (0xaa4d0a, 0xaa46d0), (0xaa4e51, 0x15a98fa),
                           (0xac81f5, 0xb9a9c0), (0xb9aa86, 0xb4aff0), (0xb9ac0d, 0x15a98fa),
                           (0xb9ac8f, 0xb4aff0),
                           (0xac79ac, 0xb4d3f0), (0xac79e4, 0xb56fd0), (0xac79fe, 0xb4d3f0),
                           (0xb5701f, 0xb5c280), (0xac7ad6, 0xb642c0), (0xac7b5c, 0xb642c0),
                           (0xac7b8a, 0xb64290), (0xac81b9, 0xbf17b0), (0xac817c, 0xaa6960),
                           (0xac800f, 0xbf1210), (0xac8035, 0xbf1240), (0xac8055, 0xbf0fe0),
                           (0xac8063, 0xbf1240), (0xbf1138, 0xc452c0), (0xbf11fd, 0xc452c0),
                           (0xc45366, 0xc45af0), (0xc45de8, 0xaa4ee0), (0xc45691, 0xb4aff0),
                           (0xc4598c, 0xb4aff0),
                           (0xac7d5d, 0xac9090), (0xac7f79, 0xbf1930), (0xac7f90, 0xbf1d70),
                           (0xac7fba, 0xac9010),
                           (0xaca33d, 0xac96d0), (0xaca34e, 0xbf1230), (0xaca370, 0xbf0ed0),
                           (0xaca3c3, 0xbf0bb0), (0xbf0c1a, 0xaa26b0), (0xbf0c4a, 0xaa36f0),
                           (0xbf0d36, 0xaa36f0), (0xbf0df5, 0xaa36f0), (0xbf0e8e, 0xaa36f0),
                           (0xbf0e9f, 0xc45260), (0xbf0ee1, 0xaa2770),
                           (0xac98c3, 0xad7d00), (0xac9909, 0xad8530), (0xac992e, 0xbecaa0),
                           (0xac9960, 0xac9010), (0xac997f, 0xac9090), (0xac9ae6, 0xad8530),
                           (0xac9b0b, 0xbecaa0), (0xac9bbf, 0xac9010), (0xac9bda, 0xac9090),
                           (0xac9c0a, 0xbf45a0), (0xac9ccb, 0xbf4310), (0xac9ce7, 0xbf4310),
                           (0xbf44fd, 0xb4cef0), (0xbf494d, 0xb4cef0), (0xb4dd05, 0xb5c280),
                           (0xb4dd58, 0xb6d390), (0xb4dd65, 0xb4b240), (0xb4ddc6, 0xb5c3e0),
                           (0xb4dd84, 0xb4aff0), (0xb4dd8f, 0xb6c550),
                           (0xb5744a, 0xb7eff0), (0xb7f023, 0xb7ef10), (0xb7b51c, 0xb7ef10),
                           (0x10d4675, 0xb6da60), (0x10d4697, 0x10d5f40), (0xb6da92, 0xb6e8f0),
                           (0xb6daa3, 0xb67eb0), (0xb6ea85, 0xc03870), (0xb6eafa, 0xc07070), (0xb6f2d6, 0xc07070),
                           (0xb6d5ef, 0xb67210),
                           (0xc0309e, 0xaa3f40),
                           (0xbcae1f, 0xac6cb0), (0xbcae39, 0xac6cb0), (0xac6f73, 0xac6b60),
                           (0xac6f89, 0xaca000), (0xaca0d4, 0xbf3ed0), (0xaca0e5, 0xbf3c40),
                           (0x5499fe, 0xac8fe0), (0xac9055, 0xaa5f70), (0xac9069, 0xbf06e0),
                           (0xaca125, 0xac9010), (0xaca166, 0xbf4da0), (0xaca177, 0xac9090),
                           (0xaca1df, 0xbf1930), (0xaca1f1, 0xbf06e0), (0xaca21c, 0xbf17b0),
                           (0xac8d4d, 0xaca000), (0xac8dd8, 0xaca440), (0xaca780, 0xbf4da0),
                           (0xaca579, 0xad8670), (0xaca5e9, 0xbf1250), (0xaca618, 0xbecaa0),
                           (0xaca644, 0xbf5460), (0xaca64c, 0xac6cc0), (0xaca66e, 0xbf55d0),
                           (0xaca8df, 0xbf1590), (0xaca949, 0xad8670), (0xaca96f, 0xad8860),
                           (0xad8906, 0xbecaa0), (0xad8983, 0xbecaa0), (0xacaa11, 0xbf1410),
                           (0xacaa9d, 0xbf1d70), (0xacab79, 0xbf1410), (0xacab86, 0xad84b0),
                           (0xac8bd4, 0xac9dd0), (0xac8bee, 0xaca2d0), (0xac8c91, 0xbf1d70),
                           (0xac9eb3, 0xbf1590), (0xac9f20, 0xad8860), (0xac9f44, 0xbf1410),
                           (0xbf3d11, 0xaa8220), (0xbf3d25, 0xbf2d40), (0xaa8234, 0xaa4730),
                           (0xbf3ef5, 0xb5b3b0), (0xbf3f6b, 0xbf4fb0), (0xbf4ff8, 0xb4f5a0),
                           (0xb4f5a4, 0xc02200), (0xc022b1, 0xaa3f40), (0xbf5005, 0xaa8220),
                           (0xbcb814, 0xaa8420), (0xbcb858, 0x551c60), (0xbcbd0b, 0xbda400),
                           (0xbcc9a8, 0xbd72c0), (0xbcc9d1, 0xbccd60), (0xbccded, 0xaed200),
                           (0xbcf2ff, 0xad4280), (0xbccab6, 0xad2300), (0xbccac4, 0xad41c0),
                           (0xbccc0a, 0xaeca70), (0xbccc1f, 0xad2300), (0xbccc9a, 0xad41c0),
                           (0xbccd0c, 0xad41c0),
                           (0xad23f5, 0xaf9710), (0xad2449, 0xad7f70), (0xad24d5, 0xaf0820),
                           (0xad2711, 0xad42b0), (0xad44e7, 0xa9dd40), (0xad2e88, 0xa9ddf0),
                           (0xad2d34, 0xad4560), (0xad3243, 0xaa4ee0), (0xad3f75, 0xad6c00),
                           (0xad40be, 0xad42a0),
                           (0xad2bb0, 0xad4a90), (0xad4b08, 0xad4da0), (0xad4e5a, 0xad5ac0),
                           (0xad4f1f, 0xad6220), (0xad4f05, 0xad5030), (0xad65dc, 0xbf73a0),
                           (0xad5279, 0xad68f0), (0xad6957, 0xad6ba0), (0xad58a0, 0xad6d00),
                           (0xad5c7e, 0x3fa250), (0xad5fbb, 0xad6d00), (0xad6003, 0xad6d00),
                           (0xad262a, 0xbf06e0), (0xad2820, 0xad87b0), (0xad878e, 0xaa5f70),
                           (0xad3fa7, 0xaa5f70), (0xad3faf, 0xad84b0), (0xad3fdd, 0xbf06e0),
                           (0xbcce2e, 0xbf1d70), (0xbccb3c, 0xbd9090),
                           (0xbe047a, 0xadd7d0), (0xbe0493, 0xace3b0), (0xbe04c3, 0xae9710),
                           (0xbceee4, 0xbcc2c0), (0xbcf043, 0xbe03d0), (0xbcf207, 0xbcc2c0),
                           (0xbcf2b3, 0xbccea0), (0xbcf4fc, 0xbcb290), (0xbcf50a, 0xbcc7e0),
                           (0xbcb5ac, 0xacd1d0), (0xbcb5db, 0xbcc7e0),
                           (0xbccf2f, 0xaf0470), (0xbccf52, 0xacd4b0),
                           (0xbccf7a, 0xaf0470), (0xbcd05a, 0x17eed0), (0xbcd066, 0xeb11e0),
                           (0xbc0797, 0xbcf570), (0xbc0805, 0xbcedb0), (0xbc088f, 0xbcf360),
                           (0xbc0732, 0xbc21e0), (0xbcf5ef, 0xce25f0), (0x6c08b3, 0x7c6a10),
                           (0xbc0b5a, 0xbc22d0), (0xbc2314, 0xbc3680), (0xbc2366, 0xbcfa30),
                           (0x554013, 0xbc0680), (0x74c007, 0x553fc0),
                           (0x55425b, 0xbc0c90), (0xbc0ce9, 0xbcf690), (0xbc0d35, 0xbc1600),
                           (0x6b62f3, 0x6f31a0), (0x6f3278, 0x1f3a20), (0x6f329a, 0x78db80),
                           (0x78db8a, 0x6dfbc0), (0x6dfbe9, 0x552eb0), (0x6dfc19, 0x6e1ca0),
                           (0x6dfc33, 0x66f700), (0x6dfc50, 0x6e2110), (0x6dfc68, 0x54f980),
                           (0x6dfcb8, 0x54fac0), (0x6dfcce, 0x7d7ac0), (0x6b61a0, 0x554220),
                           (0x66f726, 0x3b9040), (0x3b90c3, 0x3b8e80), (0x3b90d3, 0x24aee0),
                           (0x3b8ef3, 0x3be360), (0x3be379, 0x3afeb0), (0x3b8f2a, 0x3bb040),
                           (0x3bb060, 0xce25f0), (0x6e1cf1, 0x687c20), (0x6e1d52, 0x6e2250),
                           (0x6e2380, 0x700c80), (0x700cb6, 0x44ab10), (0x44ab14, 0x44b0a0),
                           (0x6e1dd0, 0x2f60c0), (0x6e1ddb, 0x5503f0),
                           (0x74bffb, 0x2fcb40), (0x2fcb50, 0x2eeb00), (0x6b638c, 0x726150),
                           (0x789954, 0x2fdeb0), (0x2fdf23, 0x2eeb00), (0x2fdf46, 0x553fc0),
                           (0x60da60, 0x60ef30), (0x60f092, 0xebb120), (0x60f09f, 0xebb120),
                           (0x60f0e0, 0xebb070), (0xebb123, 0xebbc60), (0xebc002, 0xebc170),
                           (0x6e5137, 0x77c950), (0x6e514f, 0xebb1b0), (0x6e5157, 0xebb1d0),
                           (0x6e5229, 0x7836e0), (0x6e5241, 0xebb1b0), (0x6e5249, 0xebb1d0),
                           (0x77cad9, 0xebb070), (0x77cc17, 0xebb070), (0x783828, 0xebb070),
                           (0x77cb37, 0x2676c0), (0x7837c1, 0x78a2d0), (0x78a320, 0x2676c0),
                           (0x78a3b1, 0x78bb90), (0x78a3c9, 0x78bb90), (0x7838be, 0xebb070),
                           (0x7899d6, 0x18ff80), (0x7899e9, 0x675e50), (0x67bb4a, 0x8083d0),
                           (0x808410, 0x319330), (0x67bdb8, 0x6fde30), (0x67bdc9, 0x702520),
                           (0x789364, 0x67bac0), (0x7893c4, 0x67bac0), (0x67bbbb, 0x67c380),
                           (0x789352, 0x6fde10), (0x7893b2, 0x6fde10), (0x67bb08, 0x6fde10),
                           (0x67bb99, 0x7977b0), (0x67bbb0, 0x67c210), (0x78992a, 0x8083d0),
                           (0x67bbea, 0x6d33d0), (0x67bd66, 0x722110), (0x67bdac, 0x700e00),
                           (0x78990b, 0x18ff80), (0x789939, 0x67da60), (0x789941, 0x2fdbf0),
                           (0x789949, 0x2fdd30), (0x789963, 0x723b60), (0x78996e, 0x67d930),
                           (0x2e6f5e, 0x3c65c0), (0x3c65e1, 0x3afeb0),
                           (0x6b6406, 0x687c20), (0x6b6484, 0x687c20), (0x6b64d2, 0x6b13d0),
                           (0x6b64f4, 0x5503f0), (0x550473, 0x54d4c0), (0x6b6500, 0x285a30),
                           (0x6b149c, 0xbd3350), (0x6b14bc, 0xbd3350), (0x6b14dc, 0xbd3350),
                           (0xdddfb, 0xeb0f90), (0xf2942, 0xeb0f90), (0x6b2320, 0x6b5240),
                           (0x6b52b1, 0x701250), (0x701272, 0x71cc20), (0x6b52e1, 0x6ae5c0),
                           (0x6ae67c, 0x549320), (0x549334, 0xbd0560), (0xbd062c, 0xeb11e0),
                           (0x6ae6f3, 0x3937d0), (0x6ae706, 0x6ae3e0), (0x6ae40f, 0x3e6280),
                           (0x6ae431, 0x2e6f30), (0x6ae4d7, 0x674390), (0x6743a5, 0x6f6470),
                           (0x6ae536, 0x6bdda0), (0x6ae53e, 0x4208a0), (0x6b5302, 0x702560),
                           (0x702570, 0x71cc20), (0x6b5374, 0x7a7340), (0x7a7373, 0x7a74f0),
                           (0x7a7380, 0x7a74f0), (0xbcf2b3, 0xbccea0),
                           (0x225aeb, 0xeb0f90), (0x225b03, 0xeb0f90), (0x225b1b, 0xeb0f90),
                           (0x3b90ff, 0x3b78d0), (0x3b7907, 0x4a6e70), (0x3b79de, 0x3b78d0),
                           (0x6dfce4, 0x6e2250), (0x6dfdae, 0x6e2250), (0x6e22ed, 0x10b9f0),
                           (0x6e291b, 0x553580), (0x55358e, 0x5554f0), (0x5555a8, 0xbd31d0),
                           (0x555715, 0xbd3100), (0x2253b3, 0xeb0f90), (0x2253cb, 0xeb0f90),
                           (0x225a8b, 0xeb0f90), (0x225aa3, 0xeb0f90),
                           (0xbcf71a, 0xce25f0), (0xbcf7a2, 0xacae30), (0xacc329, 0xacfc70),
                           (0x6b1db4, 0x6b7c40), (0x6b7cdc, 0x555f30),
                           (0xbc250d, 0xce0a20), (0x7c6b21, 0x2e6f30), (0x7c6cf0, 0x1544f0),
                           (0x6c0903, 0x7c6b50), (0x6c07c3, 0x7c6b70), (0x6c0863, 0x7c6ba0),
                           (0x6c0723, 0x7c6d60), (0x6c09a3, 0x7c6be0), (0x6c0813, 0x7c6d20),
                           (0x6c09f3, 0x7c6f30), (0x6c0773, 0x7c6f80), (0x6c06e3, 0x7c6fd0),
                           (0x6c0a43, 0x7c6ff0), (0x6c0953, 0x7c7010), (0x7c7038, 0x8083d0),
                           (0x7c6acc, 0x6f3110), (0x7c6caf, 0x6f3110), (0x7c6e96, 0x6f3110),
                           (0x7c6ebb, 0x6f3110), (0x7c6f59, 0x41ef20), (0x7c6fa9, 0x41ef20),
                           (0xbc0999, 0xbcf480), (0xbccf40, 0xafdba0), (0xbcf3dc, 0x2fa4b0),
                           (0xbcb53a, 0xc41730), (0xbcb566, 0xbf9330), (0xbcb582, 0xad1920),
                           (0xbcb612, 0xbdfa20), (0xbcf541, 0xbdfa20),
                           (0x24b8f3, 0x5492f0), (0x2e1d70, 0x5492f0), (0x69aad1, 0x5492f0),
                           (0x549301, 0xbd02f0), (0xbd02bc, 0xbd02f0), (0xbd030a, 0xad7d00),
                           (0xbd03aa, 0xef9250), (0xbd050f, 0xef9250),
                           (0x6b1e70, 0xbd3000), (0xbd3011, 0x551c60),
                           (0x6b1dbc, 0x687c20), (0xbd367d, 0xac6cb0), (0x6b1f02, 0xedf800),
                           (0x6b1f7d, 0x2f0e20), (0x6b1f89, 0x2f0ef0),
                           (0x7aaed3, 0x18ff80), (0x7aaf4f, 0x5486e0), (0x7aaf6b, 0x675310),
                           (0x7aafa2, 0x15a8050), (0x7ab038, 0x15a8050), (0x7ab078, 0xedf900),
                           (0xedfa13, 0x1d6580), (0xedfa23, 0x1d6580),
                           (0x5487f0, 0xbc1770), (0x5488c8, 0x53fa80), (0x53fab9, 0x5414f0),
                           (0x53f7b6, 0x541600), (0x53f7ce, 0x540780), (0x541e04, 0x540550),
                           (0x54062f, 0xfde800), (0x540706, 0xfde800),
                           (0x5405fc, 0xcde250), (0x5406c3, 0xcde250),
                           (0x548978, 0x53ff70), (0x54898a, 0x53ff70), (0x548a3c, 0x53ffc0),
                           (0x548a4d, 0x53ffc0), (0x548a90, 0x549fa0), (0x548a9d, 0x2fbdf0),
                           (0x548ac6, 0xedf800), (0xedf88a, 0xef2d40), (0x548c42, 0x2e6f30),
                           (0x53ff82, 0x5400c0), (0x53ffd7, 0x540360), (0x5404dd, 0xef8b30),
                           (0xb22815, 0xb24f70), (0xb22a3f, 0xb23f30),
                           (0xb248a3, 0xaa2410), (0xb24b9d, 0xaa2410), (0xb24df1, 0xaa2410),
                           (0xb259ee, 0xb26400), (0xb25cce, 0xb26400), (0xb26089, 0xb26400), (0xb2639d, 0xb26400),
                           (0xb1b7c3, 0xb1bff0), (0xb1bfde, 0xb1c160),
                           (0xb1ba33, 0xb1bab0), (0xb1ba03, 0xb29c00),
                           (0xb29d44, 0xad7280), (0xb1bd71, 0xb26820),
                           (0xb0212a, 0xb26820), (0xb1be6b, 0xb26de0),
                           (0xb26e4d, 0xb264a0), (0xb26e6a, 0xadc6b0), (0xb26e8b, 0xadc8d0),
                           (0xb29d02, 0xaa5f70), (0xb29d5a, 0xaed200), (0xaed8b3, 0xaecf00), (0xaecf85, 0xbf1d70),
                           (0xaed0bb, 0xaeee10), (0xaed1aa, 0xaecca0), (0xb22b54, 0xb23790), (0xb22d9b, 0xaecca0),
                           (0xaeda29, 0xaeba90), (0xaeda40, 0xaeba90), (0xaeda4e, 0xaec530),
                           (0xb22d26, 0xaeba90), (0xb232cc, 0xaa8520), (0xb233cf, 0xaec530), (0xb233db, 0xaeca40),
                           (0xb22ac9, 0xaeba90), (0xb228e5, 0xaeba90), (0xb228f0, 0xaec370),
                           (0xaebc18, 0xaedb80), (0xaebc4b, 0xaee3b0), (0xb1c136, 0xb1c3d0),
                           (0xaf133c, 0xadba30), (0xaef35a, 0xadba30), (0xb2a240, 0xadba30),
                           (0xacc0c9, 0xaef170), (0xaef1ee, 0xadba30),
                           (0xaef23f, 0xaef3c0), (0xaef308, 0xaef420), (0xaff654, 0xb1ecb0),
                           (0xaff558, 0xb00070), (0xb1ed14, 0xaa6960), (0xb1ed6c, 0xaa6960),
                           (0xae7ea5, 0xaa6960),
                           (0xaf27cd, 0xaf7c00), (0xaf7c22, 0xaf8d30), (0xaf7c54, 0xaf4600),
                           (0xbba25c, 0xbbeab0), (0xbbf377, 0xbbf5c0), (0xbbf430, 0xbbf5c0),
                           (0xbbf630, 0xa9fc60), (0xbbfa92, 0xbbea80), (0xbbfcec, 0xaa46d0),
                           (0xacfda4, 0xaef0f0), (0xacfe4a, 0xb29f40),
                           (0xc4cb65, 0xc52bd0), (0xc4cbe1, 0xc4d780), (0xc4cc17, 0xc4d720),
                           (0xc4cc44, 0xc4d800), (0xc4cce4, 0xc4d880), (0xc4d972, 0xc4df90),
                           (0xc4deb4, 0xc4df90), (0xc4dee1, 0xc4e150),
                           (0xb1ee5a, 0xb1f750), (0xaffc04, 0xab1130), (0xc4a3e2, 0xc4ac00)):
            op, rel = struct.unpack_from("<Bi", pe.d, pe.va2off(base + site))
            if op not in (0xe8, 0xe9) or site + 5 + rel != dest:
                raise ValueError(hex(site))
        if (pe.qword(base+0x20c5b40) != base+0x1a06298 or
                pe.qword(base+0x1a062a0) != base+0xbc9810 or pe.qword(base+0x1a062a8) != base+0xbc9920):
            raise ValueError("GraphPhysicsStepListener")
        for op,handler in ((4,0xb7fb6c),(19,0xb7fe11),(23,0xb7fea2)):
            for table,expected in ((0xb7f91c,0xb7f8f5),(0xb801cc,handler)):
                if struct.unpack_from("<I",pe.d,pe.va2off(base+table+4*(op-1)))[0] != expected:
                    raise ValueError(f"World operation {op} at {table:x}")
        self.stack = STACK
        self.tls = TLS
        u = self.u = Uc(UC_ARCH_X86, UC_MODE_64)
        # Map just the relevant instructions, constants and globals.
        for lo, hi in [(0xaa3000, 0xaa4000), (0x19ba000, 0x19bc000), (0xa9d000, 0xaa2000),
                        (0x7cf000, 0x7d0000), (0x6a9000, 0x6aa000), (0x675000, 0x676000),
                       (0x6d3000, 0x6d4000), (0x31df000, 0x31e0000), (0x31a5000, 0x31a6000),
                       (0x7ae000, 0x7af000), (0x78c000, 0x78e000), (0x20b6000, 0x20b7000),
                       (0x1c8000, 0x1c9000), (0x1f3000, 0x1f4000), (0x23f000, 0x240000),
                       (0x17e000, 0x17f000),
                       (0x720000, 0x724000), (0x285000, 0x286000), (0x157000, 0x158000),
                       (0xbc2000, 0xbc4000), (0x7c6000, 0x7c8000), (0x6af000, 0x6b0000),
                       (0x3b7000, 0x3bc000), (0x24a000, 0x24b000), (0x4a6000, 0x4a8000),
                       (0x3be000, 0x3bf000), (0x44a000, 0x44c000),
                       (0x146000, 0x147000), (0x185e000, 0x185f000), (0x2ee000, 0x2ef000),
                       (0x671000, 0x672000), (0x726000, 0x727000), (0x3336000, 0x3337000),
                       (0x54d000, 0x54e000), (0x2fc000, 0x2fe000), (0x2ef000, 0x2f0000),
                       (0x60e000, 0x610000), (0xebb000, 0xebf000), (0x20b4000, 0x20b5000),
                       (0x77c000, 0x77d000), (0x783000, 0x784000), (0x78a000, 0x78c000),
                       (0x319000, 0x31a000), (0x20a5000, 0x20a6000),
                       (0x6e4000, 0x6e7000),
                       (0x789000, 0x78a000), (0x797000, 0x798000), (0x799000, 0x79a000),
                       (0x3245000, 0x3246000), (0x324f000, 0x3250000), (0x6fd000, 0x6fe000),
                       (0x67b000, 0x67c000), (0x6c9000, 0x6ca000),
                       (0x71c000, 0x71d000), (0x6f6000, 0x6f7000), (0x6ae000, 0x6af000),
                       (0xbd0000, 0xbd1000), (0x393000, 0x394000), (0x3e6000, 0x3e7000),
                       (0x420000, 0x421000), (0x7a7000, 0x7a8000), (0x1931000, 0x1932000),
                       (0x209a000, 0x209b000), (0x3350000, 0x3351000), (0x20aa000, 0x20ab000),
                       (0x21a4000, 0x21a5000), (0x1a06000, 0x1a07000), (0x1ac3000, 0x1ac4000),
                       (0x6df000, 0x6e3000), (0x66f000, 0x670000), (0x7d7000, 0x7d8000),
                       (0x54f000, 0x551000), (0x21a0000, 0x21a1000), (0x3243000, 0x3244000),
                       (0x10b000, 0x10d000), (0x700000, 0x701000), (0x191e000, 0x191f000),
                       (0x1803000, 0x1804000),
                       (0x6b5000, 0x6b6000), (0x6f3000, 0x6f4000), (0x6ca000, 0x6cb000),
                       (0x41e000, 0x41f000), (0x808000, 0x809000), (0x1937000, 0x1938000),
                       (0x1824000, 0x1825000), (0x182d000, 0x182e000), (0x20cc000, 0x20cd000),
                       (0x20a7000, 0x20a8000),
                       (0x6b6000, 0x6b7000), (0xbd2000, 0xbd4000),
                       (0x689000, 0x68b000), (0x552000, 0x556000), (0x806000, 0x807000),
                       (0x677000, 0x678000), (0x1a3000, 0x1a4000), (0x1a5000, 0x1a6000),
                       (0x227000, 0x228000), (0x2079000, 0x207a000), (0x30d000, 0x30e000),
                       (0x2bc000, 0x2bd000), (0x2ad000, 0x2b1000), (0x1820000, 0x1821000),
                       (0x17ff000, 0x1800000), (0x17f6000, 0x17f7000),
                       (0x11b6000, 0x11b8000), (0x11ea000, 0x11eb000), (0x11e2000, 0x11e4000),
                       (0x31ec000, 0x31ed000),
                       (0x65c000, 0x65d000), (0x14e6000, 0x14e7000),
                       (0x154000, 0x155000), (0x3275000, 0x3276000), (0x1804000, 0x1805000),
                       (0x66c000, 0x66d000), (0x1047000, 0x1048000),
                       (0x1049000, 0x104a000), (0x1064000, 0x1067000), (0x10c7000, 0x10c9000),
                       (0x1a92000, 0x1a93000), (0x1a75000, 0x1a76000),
                       (0xc2c000, 0xc2f000), (0x1a11000, 0x1a12000),
                       (0xb9d000, 0xba2000), (0x19fa000, 0x19fb000), (0x1a7f000, 0x1a80000),
                       (0xb64000, 0xb68000), (0xb3a000, 0xb3c000), (0x19f2000, 0x19f6000),
                       (0xb60000, 0xb63000), (0xc1a000, 0xc1e000), (0xabf000, 0xac0000),
                       (0xb82000, 0xb87000), (0xb88000, 0xb8c000),
                       (0xb8d000, 0xb8e000), (0xb53000, 0xb54000), (0xb68000, 0xb6a000),
                       (0xb63000, 0xb64000), (0xb7d000, 0xb81000), (0xb8c000, 0xb8d000),
                       (0x1809000, 0x180b000), (0xb5e000, 0xb60000),
                       (0xb6f000, 0xb71000), (0xb7b000, 0xb7c000),
                       (0xcc1000, 0xcc4000), (0xc86000, 0xc87000),
                       (0xc84000, 0xc86000), (0xc94000, 0xc95000), (0xc01000, 0xc03000),
                       (0xb5b000, 0xb5d000), (0xb58000, 0xb59000), (0xb7c000, 0xb7d000),
                       (0xb6a000, 0xb6f000), (0x10d4000, 0x10da000), (0x104a000, 0x104b000),
                       (0x1106000, 0x1108000), (0x1a97000, 0x1a98000), (0xbac000, 0xbad000),
                       (0x17e5000, 0x17e6000),
                       (0xc81000, 0xc83000), (0xc95000, 0xc9d000), (0x1a1e000, 0x1a20000),
                       (0xc90000, 0xc91000),
                       (0xc93000, 0xc94000), (0xcc4000, 0xcc7000), (0xcc8000, 0xcc9000),
                       (0x15a7000, 0x15a8000), (0x1a1b000, 0x1a1c000),
                       (0xb34000, 0xb36000), (0xb3c000, 0xb3d000), (0xb3f000, 0xb40000), (0xc2f000, 0xc32000),
                       (0xc33000, 0xc35000), (0xc79000, 0xc7c000), (0xc7e000, 0xc7f000),
                       (0xc80000, 0xc81000), (0xc83000, 0xc84000), (0xc87000, 0xc8c000),
                       (0xc8d000, 0xc8f000), (0x3262000, 0x3263000),
                       (0x1956000, 0x1957000), (0x1a1a000, 0x1a1b000),
                       (0xb4c000, 0xb50000), (0x19eb000, 0x19ec000),
                       (0xb56000, 0xb58000), (0xb5d000, 0xb5e000), (0x104f000, 0x1050000),
                       (0x1a82000, 0x1a83000),
                       (0xc06000, 0xc0d000), (0xc10000, 0xc17000), (0xc1e000, 0xc1f000),
                       (0xc1f000, 0xc29000),
                       (0x1a0f000, 0x1a11000), (0x20c6000, 0x20c7000), (0xaa9000, 0xaaa000),
                       (0x7e9000, 0x7ea000),
                       (0x18c1000, 0x18c2000), (0x1980000, 0x1981000), (0x1814000, 0x1815000),
                       (0x199000, 0x19b000), (0x6c0000, 0x6c1000), (0x6b2000, 0x6b3000),
                       (0x191b000, 0x191d000), (0x1929000, 0x192b000), (0x747000, 0x748000),
                       (0x1921000, 0x1922000),
                       (0x76b000, 0x76c000), (0x2eb000, 0x2ec000), (0x7dd000, 0x7de000),
                       (0x2f0000, 0x2f1000), (0x2e7000, 0x2e8000), (0x2f5000, 0x2f7000),
                       (0x672000, 0x673000), (0x728000, 0x729000), (0x6bd000, 0x6be000),
                       (0x685000, 0x686000), (0x38c000, 0x38d000), (0x679000, 0x67a000),
                       (0x69b000, 0x69c000), (0xcc9000, 0xccc000),
                       (0x1096000, 0x1099000), (0x1a89000, 0x1a8a000), (0x1a96000, 0x1a97000),
                       (0x109a000, 0x109c000), (0xc03000, 0xc06000),
                       (0x21a3000, 0x21a4000),
                       (0x10dd000, 0x10df000), (0xce1000, 0xce2000), (0x3ff000, 0x400000),
                       (0x1067000, 0x1069000),
                       (0x1063000, 0x1064000), (0x1099000, 0x109a000), (0x1868000, 0x1869000),
                       (0x10c9000, 0x10cb000), (0x10a0000, 0x10a1000), (0x1a8a000, 0x1a8b000),
                       (0x1051000, 0x1053000), (0x1895000, 0x1896000), (0x18e2000, 0x18e3000),
                       (0x1054000, 0x1055000), (0x322000, 0x323000), (0x207e000, 0x207f000),
                       (0xb36000, 0xb38000), (0x19e6000, 0x19e8000),
                       (0xb43000, 0xb45000), (0x19ea000, 0x19eb000), (0x1094000, 0x1095000),
                       (0x1103000, 0x1104000), (0x20d1000, 0x20d2000), (0xeb000, 0xec000),
                       (0x3fd000, 0x3fe000), (0x219d000, 0x219f000), (0x3337000, 0x3338000),
                       (0x3c6000, 0x3c7000), (0x3af000, 0x3b0000), (0x20d2000, 0x20d3000),
                       (0x121b000, 0x121c000), (0xb97000, 0xb99000), (0x17fd000, 0x17fe000),
                       (0x20a8000, 0x20a9000), (0xce3000, 0xce4000),
                       (0x11c0000, 0x11c1000), (0x20d3000, 0x20d4000),
                       (0xbb3000, 0xbb6000), (0x1a12000, 0x1a13000), (0xbc9000, 0xbcb000),
                       (0x10f000, 0x110000), (0x17e1000, 0x17e2000), (0x104b000, 0x104c000),
                       (0xbd6000, 0xbd8000), (0xbd9000, 0xbda000), (0xbdf000, 0xbe1000), (0x326f000, 0x3270000),
                       (0x3fa000, 0x3fb000), (0x185f000, 0x1860000), (0x1805000, 0x1806000),
                       (0xac6000, 0xaca000), (0x20be000, 0x20bf000),
                       (0xb1b000, 0xb1d000), (0x19e2000, 0x19e3000), (0xaa5000, 0xaa6000),
                       (0xaca000, 0xad2000), (0xada000, 0xadb000), (0x15a9000, 0x15aa000),
                       (0xafe000, 0xb04000), (0xb20000, 0xb26000), (0xb29000, 0xb2b000),
                       (0x19db000, 0x19de000), (0x19bd000, 0x19c0000), (0x19e4000, 0x19e6000),
                       (0x19c2000, 0x19c5000), (0x20bf000, 0x20c1000), (0xc41000, 0xc42000),
                       (0x19cf000, 0x19d1000), (0x19d3000, 0x19d4000), (0xcd000, 0xce000),
                       (0x325c000, 0x325d000), (0x325f000, 0x3260000), (0x3270000, 0x3271000),
                       (0x17c9000, 0x17ca000),
                       (0xaac000, 0xab0000), (0xab5000, 0xab6000), (0x17f7000, 0x17f8000),
                       (0x1986000, 0x1987000), (0x1812000, 0x1813000),
                       (0x3260000, 0x3261000), (0xaaa000, 0xaac000),
                       (0x3266000, 0x3268000), (0xbdd000, 0xbdf000),
                       (0xb07000, 0xb0f000), (0xb13000, 0xb14000), (0xb27000, 0xb28000),
                       (0xbf7000, 0xbfa000), (0x19f6000, 0x19f7000), (0xcc000, 0xcd000),
                       (0xae2000, 0xae6000),
                       (0x19e0000, 0x19e2000), (0xad4000, 0xad6000), (0xca000, 0xcc000),
                       (0x1a04000, 0x1a05000), (0xbb7000, 0xbb9000), (0xbbb000, 0xbbc000),
                       (0xbb9000, 0xbbb000), (0xbbd000, 0xbc0000), (0x1865000, 0x1866000),
                       (0xb16000, 0xb1a000), (0xbb0000, 0xbb3000), (0xb04000, 0xb06000),
                       (0xb4a000, 0xb4c000), (0x1a03000, 0x1a04000), (0xb9a000, 0xb9b000),
                       (0xb28000, 0xb29000), (0x181f000, 0x1820000),
                       (0xb0f000, 0xb11000), (0x17ea000, 0x17eb000),
                       (0xab1000, 0xab2000), (0x19da000, 0x19db000), (0x19ca000, 0x19cd000),
                       (0x19c5000, 0x19c6000), (0x19c7000, 0x19ca000), (0x19ce000, 0x19cf000),
                       (0x19fb000, 0x1a01000), (0x20c1000, 0x20c2000), (0x20c5000, 0x20c6000),
                       (0xbe5000, 0xbe6000),
                       (0xaf0000, 0xafa000), (0xad2000, 0xad4000), (0x19c0000, 0x19c2000),
                       (0xae8000, 0xaeb000), (0xb1d000, 0xb20000), (0xbf0000, 0xbf1000),
                       (0x53f000, 0x541000), (0x20cf000, 0x20d0000), (0x331c000, 0x331d000),
                       (0x541000, 0x542000), (0x548000, 0x54d000), (0x2fb000, 0x2fc000),
                       (0x107c000, 0x1080000),
                       (0x7aa000, 0x7ac000), (0x18f000, 0x190000), (0x1d6000, 0x1d7000),
                       (0x1230000, 0x1233000), (0x11d6000, 0x11d7000), (0x120e000, 0x120f000),
                       (0x1210000, 0x1211000), (0x1213000, 0x1214000), (0x1216000, 0x1217000),
                       (0x11d2000, 0x11d3000), (0x1ac9000, 0x1aca000), (0x1932000, 0x1933000),
                       (0x192f000, 0x1930000), (0x798000, 0x799000), (0xedb000, 0xedc000),
                       (0x305000, 0x306000), (0xef5000, 0xef6000), (0x67c000, 0x67e000),
                       (0x673000, 0x675000), (0x6b1000, 0x6b2000), (0x6be000, 0x6bf000),
                       (0x3230000, 0x3231000), (0x741000, 0x742000),
                       (0x6ab000, 0x6ac000), (0x20ce000, 0x20cf000), (0x20d4000, 0x20d5000),
                       (0x6b7000, 0x6b8000), (0x702000, 0x703000), (0x6c2000, 0x6c3000),
                       (0x20a0000, 0x20a1000), (0x6a5000, 0x6a6000), (0x792000, 0x793000),
                       (0xbc0000, 0xbc2000), (0x2fa000, 0x2fb000), (0x1b58000, 0x1b59000), (0xafd000, 0xafe000),
                       (0xbcb000, 0xbd0000), (0xbda000, 0xbdb000), (0x551000, 0x552000),
                       (0x6ad000, 0x6ae000), (0x701000, 0x702000), (0x20b8000, 0x20b9000),
                       (0x15a8000, 0x15a9000), (0x1b53000, 0x1b54000), (0x3805000, 0x3806000),
                       (0x1e5000, 0x1e6000), (0x687000, 0x688000),
                       (0x2e6000, 0x2e7000), (0xce2000, 0xce3000), (0x1a21000, 0x1a22000),
                       (0xedf000, 0xee0000), (0xef2000, 0xef3000), (0x1a48000, 0x1a49000),
                       (0x181a000, 0x181b000), (0x18e9000, 0x18ea000), (0x1b5c000, 0x1b5d000),
                       (0x31e0000, 0x31e1000), (0x20c2000, 0x20c3000),
                       (0xbf5000, 0xbf7000), (0xbfd000, 0xbfe000), (0x325b000, 0x325c000),
                       (0x1a09000, 0x1a0a000), (0x19e3000, 0x19e4000),
                       (0x1a07000, 0x1a09000), (0xbe1000, 0xbe2000), (0xc43000, 0xc46000),
                       (0xeb0000, 0xeb3000), (0xce0000, 0xce1000), (0xbaf000, 0xbb0000),
                       (0xeeb000, 0xeec000), (0xf57000, 0xf59000), (0xf5b000, 0xf5e000),
                       (0xf61000, 0xf62000), (0xf68000, 0xf69000),
                       (0xf72000, 0xf73000), (0xf75000, 0xf76000),
                       (0x1a52000, 0x1a58000), (0xf50000, 0xf51000), (0xf52000, 0xf54000),
                       (0x1a41000, 0x1a42000),
                       (0xae6000, 0xae8000), (0x19de000, 0x19e0000), (0xadd000, 0xae2000),
                       (0xbfb000, 0xbfd000), (0xc51000, 0xc52000), (0x1a0c000, 0x1a0e000),
                       (0x1866000, 0x1867000),
                       (0x17f3000, 0x17f5000), (0xaa4000, 0xaa5000),
                       (0x1a49000, 0x1a4a000), (0xef8000, 0xefa000), (0xfde000, 0xfdf000),
                       (0xaeb000, 0xaf0000), (0xaa2000, 0xaa3000), (0xaa8000, 0xaa9000),
                       (0x17e2000, 0x17e3000), (0x1864000, 0x1865000), (0x18ea000, 0x18eb000),
                       (0x1867000, 0x1868000), (0x17ed000, 0x17ee000),
                       (0xaa6000, 0xaa8000), (0xad6000, 0xada000), (0xadc000, 0xadd000),
                       (0xbf1000, 0xbf5000), (0x183d000, 0x183e000), (0xbec000, 0xbf0000),
                       (0xc4a000, 0xc4f000), (0x1a0b000, 0x1a0c000),
                       (0x20c8000, 0x20c9000), (0xc52000, 0xc54000), (0x1835000, 0x1836000),
                       (0x1a15000, 0x1a17000), (0xcb9000, 0xcba000), (0x1a7b000, 0x1a7c000),
                       (0xadb000, 0xadc000), (0xb26000, 0xb27000), (0x1b5b000, 0x1b5c000), (0x1829000, 0x182a000),
                       (0x17c8000, 0x17c9000), (0x325a000, 0x325b000), (0x20bc000, 0x20bd000)]:
            offset = pe.va2off(base + lo)
            u.mem_map(base + lo, hi - lo, UC_PROT_READ | UC_PROT_EXEC)
            if offset is not None and offset < len(pe.d):
                u.mem_write(base + lo, pe.d[offset:offset + hi - lo])
        u.mem_map(0x100000, 0x40000)
        u.mem_write(base + 0x17c8418, struct.pack("<Q", RETURN + 16))
        u.mem_write(RETURN + 16, b"\x48\xb8" + struct.pack("<Q", TLS) + b"\xc3")
        u.mem_write(TLS + 16, struct.pack("<QQQQ", 8192, TLS + 0x1000, TLS + 0x3000, 0))
        u.mem_write(TLS + 0x58, struct.pack("<Q", TLS + 0x80))
        u.mem_write(TLS + 0x80, struct.pack("<QQQ", TLS + 0x80, 0, RETURN + 32))
        # Refuse any real heap dependency (non-null pointer or nonzero size).
        u.mem_write(RETURN + 32, b"\x4c\x09\xc2\x75\x01\xc3\xcc")
        u.mem_write(base + 0x17c8a28, struct.pack("<Q", RETURN + 48))
        # Win64 memset: save rdi, rep stosb, return original pointer.
        u.mem_write(RETURN + 48, bytes.fromhex("57 4889cf 4989c9 4c89c1 89d0 f3aa 4c89c8 5f c3"))
        u.mem_write(TLS + 8, struct.pack("<Q", TLS + 0x3000))
        u.mem_write(base + 0x17c8a38, struct.pack("<Q", RETURN + 80))
        u.mem_write(RETURN + 80, bytes.fromhex("57 56 4889cf 4889c8 4889d6 4c89c1 f3a4 5e 5f c3"))
        # Win64 memmove: CE0AB0 shifts overlapping records right; CE0980
        # shifts them left. Restore DF before returning to the caller.
        u.mem_write(base + 0x17c8a30, struct.pack("<Q", RETURN + 144))
        u.mem_write(RETURN + 144, bytes.fromhex(
            "57 56 4889cf 4889c8 4889d6 4c89c1 4839f7 760b 488d7c0fff 488d740eff fd f3a4 fc 5e 5f c3"))
        # 57152: compare the two palette-index arrays. AEDC51 only
        # consumes equality, not the sign of the CRT memcmp result.
        u.mem_write(base + 0x17c8a18, struct.pack("<Q", RETURN + 112))
        u.mem_write(RETURN + 112, bytes.fromhex("57 56 4889cf 4889d6 4c89c1 31c0 f3a6 0f95c0 5e 5f c3"))
        # Reflection for boneWeights: the exact path and first nonmatch
        # both fit in their mapped strings. AF0088 tests only equality.
        u.mem_write(base + 0x17c9120, struct.pack("<Q", RETURN + 112))
        for page, ctor in ((0x325c000, 0xcd220), (0x325b000, 0xcd780)):
            u.mem_protect(base + page, 4096, UC_PROT_READ | UC_PROT_WRITE)
            self.call(ctor)
            u.mem_protect(base + page, 4096, UC_PROT_READ)
        # Identity basis for the CC56DD restart and the B23063 motion fallback.
        u.mem_protect(base + 0x325a000, 4096, UC_PROT_READ | UC_PROT_WRITE)
        self.call(0xcaf90)
        self.call(0xcb020)
        u.mem_protect(base + 0x325a000, 4096, UC_PROT_READ)
        if struct.unpack("<4f", u.mem_read(base + 0x325a860, 16)) != (0,1,0,0):
            raise ValueError("Missing GSK restart direction")
        if struct.unpack("<12f", u.mem_read(base + 0x325a8b0, 48))[:11] != (0,0,0,0,0,0,0,1,1,1,1):
            raise ValueError("Missing identity transform initialization")
        # BF76CE selects the unpivoted lanes using the engine's SIMD masks.
        u.mem_protect(base + 0x325b000, 4096, UC_PROT_READ | UC_PROT_WRITE)
        self.call(0xcc4a0)
        u.mem_protect(base + 0x325b000, 4096, UC_PROT_READ)
        if bytes(u.mem_read(base + 0x325b810, 256)) != b"".join(
                bytes([255 if m & (1 << lane) else 0])*4 for m in range(16) for lane in range(4)):
            raise ValueError("Missing SIMD lane mask initialization")
        self.movement = Movement(self)
        from native_modifiers import member_roles
        self.modifier_roles = member_roles(self, pe)

    def call(self, rva, rcx=0, rdx=0, r8=0, r9=0, xmm0=0, xmm1=0, xmm2=0, xmm3=0, limit=50000,
             checkpoint=None):
        u = self.u
        u.mem_write(STACK, struct.pack("<Q", RETURN))
        for reg, value in ((x.UC_X86_REG_RSP, STACK), (x.UC_X86_REG_RCX, rcx),
                           (x.UC_X86_REG_RDX, rdx), (x.UC_X86_REG_R8, r8), (x.UC_X86_REG_R9, r9),
                           (x.UC_X86_REG_XMM0, bits(xmm0)), (x.UC_X86_REG_XMM1, bits(xmm1)),
                           (x.UC_X86_REG_XMM2, bits(xmm2)), (x.UC_X86_REG_XMM3, bits(xmm3))):
            u.reg_write(reg, value)
        try:
            start = self.base + rva
            if checkpoint:
                at, inspect = checkpoint
                u.emu_start(start, RETURN, count=limit)
                start = u.reg_read(x.UC_X86_REG_RIP)
                if start != self.base + at:
                    raise RuntimeError(f"Missed checkpoint {at:x}")
                context = u.context_save()
                sp = u.reg_read(x.UC_X86_REG_RSP)
                stack = bytes(u.mem_read(sp, STACK+64-sp))
                inspect()
                u.mem_write(sp, stack)
                u.context_restore(context)
            u.emu_start(start, RETURN, count=limit)
        except UcError as e:
            raise RuntimeError(f"{rva:x}: {e} at {u.reg_read(x.UC_X86_REG_RIP)-self.base:x}") from e
        if (u.reg_read(x.UC_X86_REG_RIP) != RETURN or
                struct.unpack("<Q", u.mem_read(TLS + 24, 8))[0] != TLS + 0x1000):
            raise RuntimeError("Instruction limit or unbalanced scratch allocator")
        return struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM0) & 0xffffffff))[0]

    def offset(self, value):
        self.u.mem_write(STACK + 40, struct.pack("<f", value))

    def info(self, addr, duration, points, time):
        data = bytearray(80)
        for i, (event, at) in enumerate(points):
            struct.pack_into("<if", data, 8 * i, event, at)
        struct.pack_into("<fffBB", data, 64, 1 / duration, time, 1, len(points), 1)
        self.u.mem_write(addr, bytes(data))

    def pair(self, a, b, t, weight):
        self.info(A, *a, t)
        self.info(B, *b, 0)
        mapped = self.call(0xb26de0, rdx=A, r8=B, xmm0=t)
        self.u.mem_write(OUT, bytes(80))
        self.u.mem_write(OUT + 128, struct.pack("<QQff", A, B, 1 - weight, weight))
        self.u.mem_write(STACK + 40, struct.pack("<QQ", 1, OUT))
        self.call(0xb26820, OUT + 128, 2, OUT + 144)
        result = self.u.mem_read(OUT, 80)
        freq, local, speed, count = struct.unpack_from("<fffB", result, 64)
        return dict(mapped=mapped, duration=1/freq, local=local, speed=speed,
                    points=[struct.unpack_from("<if", result, 8*i) for i in range(count)])

    def blend(self, angle, sign, w):
        a = [1, 2, 3, 0, 0, 0, 0, 1, 1, 1, 1, 0]
        b = [-2, 3, 8, 0, 0, sign*math.sin(angle/2), 0, sign*math.cos(angle/2), 1, 2, .5, 0]
        self.u.mem_write(A, struct.pack("<12f", *a))
        self.u.mem_write(B, struct.pack("<12f", *b))
        self.u.mem_write(STACK + 40, struct.pack("<Q", OUT))
        self.call(0xbf1d70, 1, A, B, xmm3=w)
        result = struct.unpack("<12f", self.u.mem_read(OUT, 48))
        # SampleTracks on a two-key, single-track clip without float curves.
        self.u.mem_write(A, struct.pack("<24f", *a, *b))
        self.u.mem_write(B, bytes(0x58))
        self.u.mem_write(B, struct.pack("<Q8xIfI", self.base + 0x1a0b998, 1, 1, 1))
        self.u.mem_write(B + 0x38, struct.pack("<QII", A, 2, 2))
        self.u.mem_write(OUT, bytes(48))
        self.u.mem_write(STACK + 40, bytes(8))
        self.call(0xc4a170, B, r8=OUT, xmm1=w)
        return dict(a=a, b=b, w=w, result=result, sample=struct.unpack("<12f", self.u.mem_read(OUT, 48)))

    def replay(self, a, b, seconds=2, hz=30, sync=True):
        # Minimal graph: two precomputed child sync records and one effect.
        # The children inherit the empty SetLocalTime slot; observe their
        # sync records, not clip generation. Supply a real hkPointerMap.
        put = lambda addr, fmt, *values: self.u.mem_write(addr, struct.pack("<" + fmt, *values))
        self.u.mem_write(EFFECT, bytes(0x4000))
        put(CONTEXT, "Q", CONTEXT + 0x100)
        put(CONTEXT + 0x158, "Q", GRAPH)
        put(GRAPH + 0x98, "QQ", GRAPH + 0x200, GRAPH + 0x210)
        put(GRAPH + 0x200, "Q", INFOS)
        put(GRAPH + 0x210, "QII", GRAPH + 0x300, 3, 7)
        self.u.mem_write(GRAPH + 0x300, b"\xff" * 128)
        left, right, parent = INFOS, INFOS + 144, INFOS + 288
        self.info(left, *a, a[0]*.81)
        self.info(right, *b, 0)
        for index, node in enumerate((EFFECT + 0x210, EFFECT + 0x420, EFFECT)):
            put(node, "Q", self.base + 0x19e2d88)
            put(GRAPH + 0x300 + 16 * ((node >> 4) & 7), "QQ", node, index)
            put(INFOS + 144*index + 0x58, "Q", node)
            put(INFOS + 144*index + 0x85, "B", 1)
        put(EFFECT + 0x50, "ffH", seconds, 0, 2 if sync else 0)
        put(EFFECT + 0x60, "QQ", EFFECT + 0x210, EFFECT + 0x420)
        put(EFFECT + 0x80, "f", seconds)
        clocks = []
        for i in range(math.ceil(seconds * hz) + 3):
            self.call(0xb1ba30, EFFECT, CONTEXT)
            self.call(0xb1b7c0, EFFECT, CONTEXT, xmm2=1/hz)
            if sync:
                local, = struct.unpack("<f", self.u.mem_read(parent + 68, 4))
                pair = [self.call(0xb26de0, rdx=parent, r8=child, xmm0=local) for child in (left, right)]
                for child, value in zip((left, right), pair):
                    put(child + 68, "f", value)
                clocks.append(pair)
            self.call(0xb1ba40, EFFECT)
            if self.u.reg_read(x.UC_X86_REG_AL):
                return dict(steps=i + 1, clocks=clocks, seconds=seconds, hz=hz)
        raise ValueError("Effect did not finish")


def vectors(native):
    curves = [[curve, i/256, native.call(0xad7280, rcx=curve, xmm1=i/256)]
              for curve in range(4) for i in range(257)]
    cases = [
        ((2, []), (1, [])),
        ((41/30, [(1, 0)]), (1.500709176, [(1, .55)])),
        ((1, [(1, .1), (2, .4)]), (2, [(2, .25), (1, 1.5)])),
        ((2, [(1, .25), (3, .35), (2, 1.25)]), (1, [(1, .125), (2, .875)])),
        ((1, [(1, .1)]), (2, [(2, .5)])),
        ((1, [(i, i/8) for i in range(8)]), (1.5, [((i+2)%8, i*1.5/8) for i in range(8)])),
    ]
    pairs = []
    for (da, pa), (db, pb) in cases:
        rows = []
        for i in range(65):
            t = da * i/65
            w = (i % 5) / 4
            rows.append(dict(t=t, w=w, **native.pair((da, pa), (db, pb), t, w)))
        pairs.append(dict(a=da, b=db, pa=pa, pb=pb, rows=rows,
                          clocks=native.replay((da, pa), (db, pb))["clocks"]))
    poses = [native.blend(angle, sign, i/16) for angle in (.1, 1.3, 2.9)
             for sign in (-1, 1) for i in range(17)]
    ends = [native.replay(*cases[0], seconds, hz, False)
            for seconds in (0, .01, .045, .1, .16, .18, .2, .5, 1, 2) for hz in (30, 60, 120)]
    return dict(sha256=SHA, curves=curves, pairs=pairs, poses=poses, ends=ends,
                movement=native.movement.vectors(), **track_vectors(native))


def write_groups(stream, result, keep=()):
    """Release completed groups; only keep lists that later probes extend."""
    for key in list(result):
        if key in keep:
            continue
        stream.write(b"," if stream.tell() else b"{")
        stream.write(json.dumps(key).encode() + b":")
        stream.write(json.dumps(result.pop(key), allow_nan=False, separators=(",", ":")).encode())


def collect(native, args, output):
    result = vectors(native)
    from native_movement import tweener_inputs, tweeners
    result["tweeners"] = list(tweeners(native, tweener_inputs(native, result["movement"])))
    from native_arbiter import registry_cases, routes
    result["arbiter"] = list(routes(native, tweener_inputs(native, result["movement"])))
    result["registry"] = list(registry_cases(native, result["movement"]))
    from native_transform import synced, interpolated
    result["synced"] = list(synced(native))
    result["published"] = list(synced(native, publish=True))
    result["interpolated"] = list(interpolated(native))
    result["scaledPublication"] = list(interpolated(native, scaled=True))
    from native_cadence import deadlines, active_deadlines, cadence
    result["deadlines"] = list(deadlines(native))
    result["cadence"] = list(cadence(native))
    result["zeroCadence"] = list(cadence(native, zero=True))
    from native_scene import scene_bones, scene_import
    result["sceneBones"] = list(scene_bones(native))
    result["sceneImport"] = list(scene_import(native))
    import native_foot
    result["footRays"] = list(native_foot.vectors(native))
    if args.stock:
        from native_stock import stock
        import native_offset, native_spline
        with tempfile.TemporaryFile(dir=args.scratch) as stream:
            # Keep temporary matcher allocations and Win64 TLS isolated from the cache packer.
            from native_machine import allocator
            from native_expression import guards
            spline = Native(args.exe)
            allocator(spline)
            spline.machine_scratch = guards(spline)
            result["stockOffsets"] = list(native_offset.vectors(spline, args.stock))
            result["wideSplines"] = list(native_spline.wide_splines(spline, args.stock))
            native_spline.samples(spline, args.stock, stream)
            stream.seek(0)
            subprocess.run(["dotnet", str(args.dll), "--verify-splines"], check=True, stdin=stream)
        result["stock"] = stock(native, args.stock)
    from native_machine import (vectors as machines, graph_vectors, reference_states, tree_machine_vectors, synchronized_returns,
                                wrapped_clip_returns, bound_vectors, trimmed_vectors, enforced_vectors)
    result["machines"] = list(machines(native))
    from native_machine import condition_vectors
    result["conditionMachines"] = list(condition_vectors(native))
    result["activeDeadlines"] = list(active_deadlines(native))
    from native_pump import pump, fading_pump
    result["pump"] = list(pump(native))
    result["fadingPump"] = list(fading_pump(native))
    result["fadingPump"].extend(fading_pump(native, moving=True))
    result["pairPump"] = list(fading_pump(native, moving=True, pairs=True))
    result["nestedPump"] = list(fading_pump(native, moving=True, nested=True))
    from native_manager import managers, embedded
    result["managers"] = list(managers(native))
    from native_manager import object_managers
    result["objectManagers"] = list(object_managers(native))
    result["embeddedManager"] = list(embedded(native))
    result["zeroManager"] = list(embedded(native, zero=True))
    result["partialManager"] = list(embedded(native, partial=True))
    result["sceneFeet"] = list(embedded(native, feet=True))
    result["liveFeet"] = list(embedded(native, solve=True))
    result["liveQuadruped"] = list(embedded(native, quadruped=True))
    result["liveBoxes"] = list(embedded(native, boxes=True))
    from native_movt import movement_types
    result["movementTypes"] = list(movement_types(native))
    result["taggedTypes"] = list(movement_types(native, tagged=True))
    from native_notify import notifications, fading_notifications
    result["notifications"] = list(notifications(native))
    result["fadingNotifications"] = list(fading_notifications(native))
    result["pairNotifications"] = list(fading_notifications(native, pairs=True))
    result["nestedNotifications"] = list(fading_notifications(native, nested=True))
    from native_actions import action_graphs
    result["actionGraphs"] = list(action_graphs(native))
    result["managedActors"] = list(synced(native, managed=True))
    result["embeddedActors"] = list(synced(native, managed=True, embedded=True))
    result["feedback"] = list(synced(native, managed=True, embedded=True, feedback=True))
    result["actionFeedback"] = list(synced(native, managed=True, embedded=True, feedback=True, actions=True))
    result["preparedFeedback"] = list(synced(native, managed=True, embedded=True, feedback=True, actions=True, prepared=True))
    from native_jobs import scheduled, process_lists
    result["scheduledFeedback"] = list(scheduled(native))
    result["processLists"] = list(process_lists(native))
    result["ordinaryFeedback"] = list(synced(native, managed=True, embedded=True, feedback=True,
                                              actions=True, prepared=True, scheduled=True, ordinary=True))
    from native_physical import physical
    result["physicalFeedback"] = list(physical(native))
    result["terrainFeedback"] = list(physical(native, exterior=True))
    result["footFeedback"] = list(physical(native, exterior=True, feet=True))
    result["boxFeedback"] = list(physical(native, exterior=True, boxes=True))
    result["solidFeedback"] = list(physical(native, exterior=True, solid=True))
    result["ledgeFeedback"] = list(physical(native, exterior=True, ledge=True))
    from native_update import update_data
    result["actorUpdate"] = list(update_data(native))
    result["selection"] = list(synced(native, selection=True))
    result["ragdollEvents"] = list(synced(native, ragdoll=True))
    result["ragdollManager"] = list(synced(native, ragdoll=True, managed=True))
    result["ragdollGates"] = list(synced(native, ragdoll=True, managed=True, gates=True))
    result["ragdollFeet"] = list(synced(native, ragdoll=True, managed=True, feet=True))
    from native_capture import captures, insertions
    result["ragdollCapture"] = list(captures(native))
    result["ragdollInsertion"] = list(insertions(native))
    result["ragdollAlignment"] = list(insertions(native, alignment=True))
    from native_registration import registrations, world_clocks
    result["worldClocks"] = list(world_clocks(native))
    result["rebasedClocks"] = list(world_clocks(native,rebase=True))
    from native_toi import queues, responses as toi_responses, simple as simple_toi, limits as toi_limits
    result["toiQueues"] = list(queues(native))
    result["toiResponses"] = list(toi_responses(native))
    result["toiSeparating"] = list(toi_responses(native,separating=True))
    result["simpleToi"] = list(simple_toi(native))
    result["movedToi"] = list(simple_toi(native,moved=True))
    result["nestedMoves"] = list(simple_toi(native,moved=True,nested=True))
    result["fixedMoves"] = list(simple_toi(native,moved=True,fixed_moves=True))
    from native_full_toi import full
    result["fullToi"] = list(full(native))
    result["detachedToi"] = list(full(native,512,detach=True))
    result["socketToi"] = list(full(native,512,sockets=True))
    result["mixedToi"] = list(full(native,512,contact=True))
    result["islandBudgets"] = list(full(native,768,budgets=True))
    result["toiLimits"] = list(toi_limits(native))
    from native_toi import frames as toi_frames
    result["toiFrames"] = list(toi_frames(native))
    result["memoryFrames"] = list(toi_frames(native,memory=True))
    from native_toi import planes as toi_planes, casts as toi_casts
    result["toiPlanes"] = list(toi_planes(native))
    result["toiCasts"] = list(toi_casts(native))
    result["toiFrozen"] = list(toi_casts(native,512,integrated=True))
    result["clockedCasts"] = list(toi_casts(native,512,integrated=True,clocked=True))
    result["fullCasts"] = list(toi_casts(native,512,integrated=True,clocked=True,full=True))
    result["managedCasts"] = list(toi_casts(native,512,integrated=True,clocked=True,managed=True))
    result["constrainedCasts"] = list(toi_casts(native,512,integrated=True,clocked=True,full=True,managed=True))
    result["criticalCasts"] = list(toi_casts(native,592,integrated=True,clocked=True,full=True,managed=True,critical=True))
    result["budgetCasts"] = list(toi_casts(native,416,integrated=True,clocked=True,full=True,managed=True,critical=True,budgets=True))
    from native_toi_frontier import frontier
    result["toiFrontier"] = list(frontier(native))
    result["toiStreams"] = list(frontier(native,solve=True))
    result["toiDiscovery"] = list(toi_casts(native,512,listeners=True))
    from native_toi import manifolds as gsk_manifolds, reductions as gsk_reductions
    result["gskManifolds"] = list(gsk_manifolds(native))
    result["gskReduction"] = list(gsk_reductions(native))
    result["ragdollRegistration"] = list(registrations(native))
    result["ragdollLive"] = list(synced(native, ragdoll=True, managed=True, registration=True))
    result["poweredLive"] = list(synced(native, ragdoll=True, managed=True, powered=True))
    result["motorLive"] = list(synced(native, ragdoll=True, managed=True, powered="motors"))
    result["hingeLive"] = list(synced(native, ragdoll=True, managed=True, powered="hinges"))
    from native_drive import routes
    result["driveRoutes"] = list(routes(native))
    from native_motors import motors, hinges, keyframes, hard_drive, conversions
    result["motors"] = list(motors(native))
    result["hinges"] = list(hinges(native))
    result["keyframeVelocities"] = list(keyframes(native))
    result["hardDrive"] = list(hard_drive(native))
    result["lockedDrive"] = list(hard_drive(native, locked=True))
    result["queuedDrive"] = list(hard_drive(native, locked=True, queued=True))
    result["motionConversions"] = list(conversions(native))
    result["linkedConversions"] = list(conversions(native,linked=True))
    result["contactConversions"] = list(conversions(native,linked=True,contacts=True))
    result["filterCasts"] = list(conversions(native,linked=True,contacts=True,predictive=True))
    result["crossingCasts"] = list(conversions(native,linked=True,contacts=True,predictive=True,crossings=True))
    result["solvedConversions"] = list(conversions(native,linked=True,contacts=True,solving=True))
    result["timedSupports"] = list(conversions(native,linked=True,contacts=True,solving=True,timed=True))
    result["impactSupports"] = list(conversions(native,linked=True,contacts=True,solving=True,timed=True,simple=True))
    result["fullSupports"] = list(conversions(native,linked=True,contacts=True,solving=True,timed=True,full=True))
    result["multiSupports"] = list(conversions(native,linked=True,contacts=True,solving=True,timed=True,full=True,multiple=True))
    result["liveConversions"] = list(hard_drive(native,locked=True,queued=True,live=True))
    result["timedDrive"] = list(hard_drive(native,locked=True,queued=True,live=True,timed=True))
    from native_rigid import hierarchy, controllers, free_motion, accumulators
    result["accumulators"] = list(accumulators(native))
    result["solverSteps"] = list(accumulators(native, solve=True))
    result["angularRows"] = list(accumulators(native, solve=True, angular=True))
    result["angularAtoms"] = list(accumulators(native, solve=True, angular="atoms"))
    result["hingeAtoms"] = list(accumulators(native, solve=True, angular="hinge"))
    result["socketAtoms"] = list(accumulators(native, solve=True, angular="socket"))
    result["ragdollAtoms"] = list(accumulators(native, solve=True, angular="ragdoll"))
    result["contactAtoms"] = list(accumulators(native, solve=True, angular="contact"))
    # C26672 writes the properties pointer over the leading normal
    # before export. Replay identical inputs with different address bits.
    for arena in (0x3f800000, 0x13f800000, 0xbf800000):
        result["contactAtoms"].extend(accumulators(native, solve=True, angular="contact", arena=arena, batches=64))
    result["pairedContacts"] = list(accumulators(native, solve=True, angular="paired"))
    result["pairedLimits"] = list(accumulators(native, solve=True, angular="pairedLimits"))
    result["frictionContacts"] = list(accumulators(native, solve=True, angular="friction"))
    result["rollingContacts"] = list(accumulators(native, solve=True, angular="rolling"))
    result["freeMotion"] = list(free_motion(native))
    result["thinMotion"] = list(free_motion(native, thin=True))
    result["freeWorld"] = list(free_motion(native, timed=True))
    result["hierarchy"] = list(hierarchy(native))
    result["rigidDrive"] = list(hard_drive(native, rigid=True))
    result["rigidControllers"] = list(controllers(native))
    result["reactivate"] = list(hard_drive(native, rigid="reactivate"))
    result["mixedDrive"] = list(hard_drive(native, locked=True, rigid=True))
    result["rigidLive"] = list(synced(native, ragdoll=True, managed=True, powered="rigid"))
    result["releaseLive"] = list(synced(native, ragdoll=True, managed=True, powered="release"))
    result["timedLive"] = list(synced(native, ragdoll=True, managed=True, powered="timed"))
    result["freeLive"] = list(synced(native, ragdoll=True, managed=True, powered="free"))
    result["jointLive"] = list(synced(native, ragdoll=True, managed=True, powered="joint"))
    result["sleepingLive"] = list(synced(native, ragdoll=True, managed=True, powered="sleeping"))
    result["pressureRigs"] = list(synced(native, ragdoll=True, managed=True, powered="pressure"))
    result["retryRigs"] = list(synced(native, ragdoll=True, managed=True, powered="retry"))
    result["filterRigs"] = list(synced(native, ragdoll=True, managed=True, powered="filterRetry"))
    result["sleepingSupport"] = list(synced(native, ragdoll=True, managed=True, powered="sleepingSupport"))
    result["sleepingInternal"] = list(synced(native, ragdoll=True, managed=True, powered="sleepingInternal"))
    result["sleepingBridge"] = list(synced(native, ragdoll=True, managed=True, powered="sleepingBridge"))
    result["sleepingPair"] = list(synced(native, ragdoll=True, managed=True, powered="sleepingPair"))
    result["sleepingSeparate"] = list(synced(native, ragdoll=True, managed=True, powered="sleepingSeparate"))
    result["groupedRigs"] = list(synced(native, ragdoll=True, managed=True, powered="grouped"))
    result["rebasedRigs"] = list(synced(native, ragdoll=True, managed=True, powered="rebased"))
    result["watchdogRigs"] = list(synced(native, ragdoll=True, managed=True, powered="guarded"))
    result["continuousRigs"] = list(synced(native, ragdoll=True, managed=True, powered="guardedContinuous"))
    result["jointReports"] = list(synced(native, ragdoll=True, managed=True, powered="reports"))
    result["contactLive"] = list(synced(native, ragdoll=True, managed=True, powered="patches"))
    result["contactCallbacks"] = list(synced(native, ragdoll=True, managed=True, powered="callbacks"))
    result["limitedSupport"] = list(synced(native, ragdoll=True, managed=True, powered="limited"))
    result["movingContacts"] = list(synced(native, ragdoll=True, managed=True, powered="moving"))
    from native_manifold import lifetimes, coefficients, capsule_features, impact_limits
    result["impactLimits"] = list(impact_limits(native))
    result["impactModifiers"] = list(impact_limits(native,modifiers=True))
    result["impactPairs"] = list(impact_limits(native,dynamic=True))
    result["capsuleFeatures"] = list(capsule_features(native))
    result["contactCoefficients"] = list(coefficients(native))
    result["contactLifetimes"] = list(lifetimes(native))
    result["contactGrowth"] = list(lifetimes(native,growth=True))
    result["contactListeners"] = list(lifetimes(native,listeners=True))
    result["changingContacts"] = list(synced(native, ragdoll=True, managed=True, powered="changing"))
    result["growingContacts"] = list(synced(native, ragdoll=True, managed=True, powered="growing"))
    result["refitContacts"] = list(synced(native, ragdoll=True, managed=True, powered="refit"))
    result["sweptIslands"] = list(synced(native, ragdoll=True, managed=True, powered="sweep"))
    result["linkedIslands"] = list(synced(native, ragdoll=True, managed=True, powered="links"))
    for mode in ("continuousLinks","continuousSupport","gskSupport","movedRigs","movedSleep","queuedMoves","failedMoves","sharedMoves"):
        result[mode] = list(synced(native, ragdoll=True, managed=True, powered=mode))
    from native_islands import merges, sleep, sleep_world, splits
    result["islandMerges"] = list(merges(native))
    result["islandActions"] = list(merges(native,scheduling=True))
    result["bodyOperations"] = list(merges(native,cases=256,operations=True))
    result["islandSleep"] = list(sleep(native))
    result["agentWake"] = list(sleep(native,agents=True))
    result["sleepWorld"] = list(sleep_world(native))
    result["rebasedWorld"] = list(sleep_world(native,rebase=True))
    result["pressureWorld"] = list(sleep_world(native,rebase=True,pressure=True))
    result["smallIslands"] = list(sleep_world(native,consolidate=True))
    result["sleepMerges"] = list(sleep_world(native,migration=True))
    result["islandSplits"] = list(splits(native))
    result["splitActivity"] = list(splits(native,activity=True))
    result["splitGrouping"] = list(splits(native,cases=1152,grouping=True))
    result["watchdogSplits"] = list(splits(native,cases=576,grouping=True,watchdog=True))
    result["splitConsolidation"] = list(splits(native,activity=True,consolidate=True))
    result["joinedIslands"] = list(synced(native, ragdoll=True, managed=True, powered="joined"))
    result["joinedMixed"] = list(synced(native, ragdoll=True, managed=True, powered="joinedMixed"))
    result["warmIslands"] = list(synced(native, ragdoll=True, managed=True, powered="warm"))
    result["separateIslands"] = list(synced(native, ragdoll=True, managed=True, powered="separate"))
    result["sphereDiscovery"] = list(synced(native, ragdoll=True, managed=True, powered="discovery"))
    result["supportCluster"] = list(synced(native, ragdoll=True, managed=True, powered="cluster"))
    result["articulatedSupport"] = list(synced(native, ragdoll=True, managed=True, powered="articulated"))
    result["capsuleSupport"] = list(synced(native, ragdoll=True, managed=True, powered="capsules"))
    result["listenerSupport"] = list(synced(native, ragdoll=True, managed=True, powered="edits"))
    result["responseSupport"] = list(synced(native, ragdoll=True, managed=True, powered="responses"))
    result["impactSupport"] = list(synced(native, ragdoll=True, managed=True, powered="impacts"))
    result["internalContacts"] = list(synced(native, ragdoll=True, managed=True, powered="internal"))
    result["mixedContacts"] = list(synced(native, ragdoll=True, managed=True, powered="mixedContacts"))
    result["constraintStorage"] = list(synced(native, ragdoll=True, managed=True, powered="constraintStorage"))
    from native_channels import channels
    result["channels"] = list(channels(native))
    from native_channels import bindings
    result["channelBindings"] = list(bindings(native))
    import native_jump
    result["launches"] = list(native_jump.vectors(native))
    result["jumpActions"] = list(native_jump.actions(native))
    result["flight"] = list(native_jump.flight(native))
    result["ground"] = list(native_jump.ground_steps(native))
    result["support"] = list(native_jump.support_steps(native))
    result["controllerFrames"] = list(native_jump.controller_frames(native))
    import native_proxy
    result["simplex"] = list(native_proxy.simplex(native))
    result["manifold"] = list(native_proxy.manifold(native))
    result["steps"] = list(native_proxy.steps(native))
    result["tilt"] = list(native_proxy.tilt(native))
    result["integration"] = list(native_proxy.integration(native))
    result["corners"] = list(native_proxy.corners(native))
    result["rotating"] = list(native_proxy.rotating(native))
    result["stairs"] = list(native_proxy.stairs(native))
    result["quadruped"] = list(native_proxy.quadruped(native))
    result["rotation"] = list(native_proxy.rotation(native))
    result["yawFrames"] = list(native_jump.controller_frames(native, adjusted=True))
    import native_stride
    result["stride"] = list(native_stride.stride(native))
    result["attachedStride"] = list(native_stride.stride(native, jumping=True, attached=True))
    result["solidStride"] = list(native_stride.stride(native, jumping=True, attached=True, solid=True))
    result["coreStride"] = list(native_stride.stride(native, jumping=True, attached=True, solid=True, penetrating=True))
    from native_linear import linear_casts, capsule_box_seeds, static_casts, cast_boundaries, capsule_triangles
    result["sphereBoxes"] = list(linear_casts(native))
    result["solidCorners"] = list(native_proxy.integration(native, multiple=True, solid=True))
    result["negativeCasts"] = list(native_proxy.integration(native, multiple=True, solid=True, grazing=True))
    result["capsuleCorners"] = list(native_proxy.integration(native, multiple=True, solid=True, capsules=True))
    from native_collector import histories, triangle_points, triangle_rays
    result["collectorHistory"] = list(histories(native))
    result["triangleRays"] = list(triangle_rays(native))
    result["trianglePoints"] = list(triangle_points(native))
    result["capsuleTriangles"] = list(capsule_triangles(native))
    result["triangleCasts"] = [r for static in (False, True)
                               for r in linear_casts(native, "capsuleTriangle", static=static)]
    result["triangleWeld"] = list(capsule_triangles(native, weld=True))
    result["weldCasts"] = [r for static in (False, True)
                           for r in linear_casts(native, "capsuleTriangle", static=static, weld=True)]
    result["triangleCorners"] = list(native_proxy.integration(native, multiple=True, solid=True, triangles=True))
    result["densePoints"] = list(native_proxy.integration(native, multiple=True, dense=True))
    result["capsulePairs"] = list(linear_casts(native, "capsules"))
    result["sphereCapsules"] = list(linear_casts(native, "sphereCapsule"))
    result["capsuleBoxSeeds"] = list(capsule_box_seeds(native))
    result["capsuleBoxContacts"] = list(capsule_box_seeds(native, contacts=True))
    result["tetrahedra"] = list(capsule_box_seeds(native, contacts=True, ties=True))
    result["capsuleBoxCasts"] = list(linear_casts(native, "capsuleBox"))
    result["coreCasts"] = list(linear_casts(native, "capsuleBox", inside=True))
    result["staticCasts"] = list(static_casts(native))
    result["castBoundaries"] = list(cast_boundaries(native))
    result["jumpStride"] = list(native_stride.stride(native, jumping=True))
    import native_actor
    result["airActions"] = list(native_actor.actions(native))
    from native_distant import distant
    result["distant"] = list(distant(native))
    result["distantFilters"] = list(distant(native, filters=True))
    result["distantSweep"] = list(distant(native, sweep=True))
    from native_terrain import terrain
    result["terrain"] = list(terrain(native))
    result["actorStride"] = list(native_stride.stride(native, jumping=True, actor_call=True))
    result["impulseStride"] = list(native_stride.stride(native, jumping=True, actor_call=True, impulses=True))
    result["finish"] = list(native_proxy.finish(native))
    import native_random
    result["machines"].extend(native_random.vectors(native, args.stock))
    import native_tags
    result["stateTags"] = list(native_tags.vectors(native))
    import native_istate
    result["stateManagers"] = list(native_istate.vectors(native))
    import native_annotations
    result["annotations"] = list(native_annotations.vectors(native))
    for duration in (.5, 1.7):
        result["annotations"].extend(native_annotations.vectors(native, duration))
    if args.stock:
        result["timedActors"] = list(native_annotations.stock_timing(native, args.stock))
        assert sum(c["enforced"] > 0 for c in result["timedActors"]) == 10
        assert sum(c["rate"] <= 0 for c in result["timedActors"]) == 23
        assert sum(bool(c["flags"] & 4) for c in result["timedActors"]) == 200
    from native_expression import vectors as expressions
    result["expressions"] = list(expressions(native, args.stock))
    result["footTargets"] = list(native_foot.targets(native))  # requires the acosf import
    import native_look
    result["look"] = list(native_look.vectors(native, args.stock))
    import native_limb
    result["limbs"] = list(native_limb.vectors(native))
    result["footModifiers"] = list(native_foot.modifiers(native, args.stock))
    from native_scene_foot import solves
    result["footDriver"] = list(solves(native))
    assert result["footDriver"] == list(solves(native, batch=True))
    result["footAlignment"] = list(solves(native, alignment=True))
    assert result["footAlignment"] == list(solves(native, batch=True, alignment=True))
    result["footScale"] = list(solves(native, scaled=True))
    assert result["footScale"] == list(solves(native, batch=True, scaled=True))
    from native_foot_cast import casts, rigid_scene, fallback_scene, registry as foot_registry, box_rays, round_rays
    result["boxRays"] = list(box_rays(native))
    result["roundRays"] = list(round_rays(native))
    from native_foot_cast import collision_filters, tilt_rays, phantom_contacts, mixed_casts
    result["collisionFilters"] = list(collision_filters(native))
    result["tiltRays"] = list(tilt_rays(native))
    result["mixedTilt"] = list(tilt_rays(native, mixed=True))
    result["mixedFoot"] = list(mixed_casts(native))
    result["phantomContacts"] = list(phantom_contacts(native))
    from native_sweep import sweeps, cancel_pairs, refresh
    result["sweeps"] = list(sweeps(native))
    result["sweepPairs"] = list(cancel_pairs(native))
    result["phantomRefresh"] = list(refresh(native))
    result["phantomMotion"] = list(refresh(native, moving=True))
    result["footCast"] = list(casts(native))
    result["rigidFootCast"] = list(casts(native, rigid_scene))
    result["fallbackFootCast"] = list(casts(native, fallback_scene))
    result["footRegistry"] = list(foot_registry(native))
    result["footRoutes"] = list(solves(native, routes=True))
    assert result["footRoutes"] == list(solves(native, batch=True, routes=True))
    result["footWriters"] = list(native_foot.writers(native))
    result["footOutputs"] = list(native_foot.outputs(native))
    result["footBindings"] = list(native_foot.bound_modifiers(native))
    result["footTransitions"] = list(native_foot.transitions(native))
    if args.legs:
        cases = native_foot.bank(args.bank, args.legs)
        with tempfile.TemporaryFile(dir=args.scratch) as stream:
            for case in native_foot.targets(native, cases):
                stream.write(json.dumps(case, allow_nan=False).encode()+b"\n")
            stream.seek(0)
            subprocess.run(["dotnet", str(args.dll), "--verify-foot-bank"], check=True, stdin=stream)
    write_groups(output, result, ("clocks", "reentries", "clips"))
    from native_machine import notification_vectors
    result["machineNotifications"] = list(notification_vectors(native))
    result["graphs"] = list(graph_vectors(native))
    result["referenceStates"] = list(reference_states(native))
    import native_sequence
    result["sequenceStates"] = list(native_sequence.vectors(native))
    result["sequenceLookups"] = list(native_sequence.lookups(native))
    result["sequenceBlends"] = list(native_sequence.blends(native))
    result["sequenceDelay"] = list(native_sequence.delayed(native))
    result["graphs"].extend(bound_vectors(native))
    from native_machine import duration_vectors, deadline_vectors, fraction_vectors, tree_fractions, clip_returns
    result["clipReturns"] = list(clip_returns(native))
    result["graphs"].extend(duration_vectors(native))
    result["graphs"].extend(deadline_vectors(native))
    result["graphs"].extend(fraction_vectors(native))
    result["graphs"].extend(tree_fractions(native))
    result["graphs"].extend(trimmed_vectors(native))
    result["graphs"].extend(enforced_vectors(native))
    import native_reverse
    result["graphs"].extend(native_reverse.graphs(native))
    result["slowFades"] = list(native_reverse.slow_fades(native))
    result["slowTrees"] = list(native_reverse.slow_trees(native))
    result["clocks"].extend(native_reverse.clocks(native))
    result["reentries"].extend(native_reverse.reentries(native))
    import native_ping_pong
    result["graphs"].extend(native_ping_pong.graphs(native))
    result["clocks"].extend(native_ping_pong.clocks(native))
    result["reentries"].extend(native_ping_pong.reentries(native))
    import native_mirror
    result["clocks"].extend(native_mirror.clocks(native))
    import native_sparse
    result["sparsePoses"] = list(native_sparse.vectors(native))
    result["sparsePoses"].extend(native_sparse.differences(native))
    result["overlayEffects"] = list(native_sparse.temporal(native))
    result["clips"].extend(native_sparse.interleaved(native))
    result["wideClips"] = list(native_sparse.wide_clips(native))
    write_groups(output, result, ("graphs",))
    result["machineTrees"] = list(tree_machine_vectors(native))
    result["syncReturns"] = list(synchronized_returns(native))
    result["wrappedReturns"] = list(wrapped_clip_returns(native))
    from native_modifiers import vectors as modifiers, payload_vectors
    result["modifierPayloads"] = list(payload_vectors(native))
    result["machineModifiers"] = list(modifiers(native))
    from native_modifiers import latch_vectors, latch_lists
    result["machineModifiers"].extend(latch_vectors(native))
    result["generatedLatches"] = list(latch_vectors(native, generate=True))
    result["latchLists"] = list(latch_lists(native))
    from native_modifiers import branch_vectors, disabled_gates
    result["machineBranches"] = list(branch_vectors(native))
    result["disabledGates"] = list(disabled_gates(native))
    from native_modifiers import enable_vectors, container_vectors
    result["machineEnables"] = list(enable_vectors(native))
    result["machineContainers"] = list(container_vectors(native))
    from native_signals import vectors as signals, bound_vectors as bound_counters
    result["boundCounters"] = list(bound_counters(native, args.stock))
    result["machineSignals"] = list(signals(native, args.stock))
    from native_edges import vectors as edges
    result["machineEdges"] = list(edges(native, args.stock))
    write_groups(output, result, ("graphs", "machineTrees"))
    from native_speed import vectors as speeds
    result["speed"] = speeds(native, args.stock)
    from native_damping import vectors as damping, vector_graphs
    result["machineDamping"] = list(damping(native, args.stock))
    result["machineDamping"].extend(vector_graphs(native))
    import native_twist
    result["twists"] = list(native_twist.vectors(native, args.stock))
    result["machineTwists"] = list(native_twist.machines(native))
    result["innerLists"] = list(native_twist.inner_lists(native))
    import native_turn
    result["turns"] = list(native_turn.vectors(native))
    result["machineTurns"] = list(native_turn.machines(native))
    result["machineLook"] = list(native_look.machines(native))
    from native_matching import vectors as matching
    result["matching"] = list(matching(native, args.stock))
    from native_mapper import vectors as mappings, sparse_vectors as sparse_candidates
    result["mappings"] = list(mappings(native, args.stock))
    result["mappings"].extend(sparse_candidates(native))
    from native_recovery import vectors as recoveries
    result["recoveries"] = list(recoveries(native))
    write_groups(output, result, ("graphs", "machineTrees"))
    from native_ragdoll import vectors as drives, transitions as drive_transitions, blenders as drive_blenders
    result["drives"] = list(drives(native, args.stock))
    result["driveTransitions"] = list(drive_transitions(native))
    result["controlBlenders"] = list(drive_blenders(native))
    import native_shared_drives
    result["sharedDrives"] = list(native_shared_drives.vectors(native))
    from native_contacts import vectors as contacts
    result["machineContacts"] = list(contacts(native, args.stock))
    from native_interp import vectors as interpolation, time_steps
    result["timeSteps"] = list(time_steps(native))
    from native_ranges import vectors as ranges
    result["eventRanges"] = list(ranges(native))
    result["machineInterpolation"] = list(interpolation(native, args.stock))
    from native_properties import vectors as properties, linked_vectors
    result["machineProperties"] = list(properties(native, args.stock))
    result["linkedVectors"] = list(linked_vectors(native))
    from native_evaluate import once_vectors, sibling_assignments, unresolved_targets, vectors as evaluations
    result["machineExpressions"] = list(evaluations(native))
    result["unresolvedTargets"] = list(unresolved_targets(native))
    result["siblingAssignments"] = list(sibling_assignments(native))
    result["machineOnce"] = list(once_vectors(native))
    from native_nested import (vectors as nested, parallel_arms, zero_arms, switch_clips, selected_machines, common_child, common_pairs, clip_handoffs, linked_arms,
                               deep_globals, shared_overlays, split_machines, directional_machines, weighted_machines,
                               changing_arms, arm_entries, nested_slots, shared_controls, control_cuts, control_triples,
                               timed_wrappers, wrapper_paths, parent_cuts, parent_returns, parent_exchanges, tree_bypasses,
                               selector_choices, fixed_triples, shared_selectors, shared_machine_selectors, synced_pairs)
    result["deepGlobals"] = list(deep_globals(native))
    from native_nested import (guarded_globals, competing_globals, bound_globals, nested_targets,
                               wrapped_globals, parent_effects, eventless_globals, interrupt_globals, linked_effects,
                               stock_global_flags)
    result["guardedGlobals"] = list(guarded_globals(native))
    result["competingGlobals"] = list(competing_globals(native))
    result["boundGlobals"] = list(bound_globals(native))
    result["nestedTargets"] = list(nested_targets(native))
    result["wrappedGlobals"] = list(wrapped_globals(native))
    result["parentEffects"] = list(parent_effects(native))
    result["eventlessGlobals"] = list(eventless_globals(native))
    result["interruptGlobals"] = list(interrupt_globals(native))
    result["linkedEffects"] = list(linked_effects(native))
    result["stockGlobalFlags"] = list(stock_global_flags(native))
    write_groups(output, result, ("graphs", "machineTrees"))
    result["nestedMachines"] = list(nested(native))
    result["linkedArms"] = list(linked_arms(native))
    result["nestedMachines"].extend(parallel_arms(native))
    result["keptArms"] = list(parallel_arms(native, keep_active=True))
    result["zeroArms"] = list(zero_arms(native))
    result["nestedMachines"].extend(parallel_arms(native, shared=True))
    result["switchMachines"] = list(parallel_arms(native, switch=True))
    result["switchMachines"].extend(parallel_arms(native, shared=True, switch=True))
    result["wrappedSwitches"] = [s for slot in (0, 1)
                                 for s in parallel_arms(native, switch=True, turn_slot=slot)]
    result["switchClips"] = list(switch_clips(native))
    result["switchTurns"] = list(parallel_arms(native, switch=True, default_turn=True))
    result["switchDirect"] = list(parallel_arms(native, switch=True, default_turn=True, direct=True))
    result["switchOverlays"] = list(parallel_arms(native, switch=True, mixed=True))
    result["blendOverlays"] = list(parallel_arms(native, mixed=True))
    result["splitMachines"] = list(split_machines(native))
    result["weightedMachines"] = list(weighted_machines(native))
    result["changingArms"] = list(changing_arms(native))
    result["armEntries"] = list(arm_entries(native))
    result["nestedSlots"] = list(nested_slots(native))
    result["sharedControls"] = list(shared_controls(native))
    result["controlCuts"] = list(control_cuts(native))
    result["controlTriples"] = list(control_triples(native))
    result["timedWrappers"] = list(timed_wrappers(native))
    result["wrapperPaths"] = list(wrapper_paths(native))
    from native_generator_effect import (vectors as generator_effects, bound_vectors as generator_bindings,
                                         composite_vectors as generator_composite)
    result["generatorEffects"] = list(generator_effects(native))
    result["generatorBindings"] = list(generator_bindings(native))
    result["generatorComposite"] = list(generator_composite(native))
    result["parentCuts"] = list(parent_cuts(native))
    result["parentReturns"] = list(parent_returns(native))
    result["parentExchanges"] = list(parent_exchanges(native))
    result["treeBypasses"] = list(tree_bypasses(native))
    result["unwrapMachines"] = list(split_machines(native, unwrap=True))
    result["directionMachines"] = list(directional_machines(native))
    result["blendLatches"] = list(parallel_arms(native, mixed=True, latch=True))
    result["sharedOverlays"] = list(shared_overlays(native))
    from native_nested import (machine_reentry, child_clip_reentry, transferred_arms, interrupted_returns,
                               deferred_states, machine_bridges, machine_wrappers, reparented_machines, reparent_entries,
                               reparent_trees, reparent_arms, mixed_bridges, outer_bridges, clip_bridges)
    result["interruptedReturns"] = list(interrupted_returns(native))
    result["transferredArms"] = list(transferred_arms(native))
    result["machineBridges"] = list(machine_bridges(native))
    result["mixedBridges"] = list(mixed_bridges(native))
    result["outerBridges"] = list(outer_bridges(native))
    result["clipBridges"] = list(clip_bridges(native))
    result["machineWrappers"] = list(machine_wrappers(native))
    result["reparents"] = list(reparented_machines(native))
    result["reparentEntries"] = list(reparent_entries(native))
    result["reparentTrees"] = list(reparent_trees(native))
    result["reparentArms"] = list(reparent_arms(native))
    result["directArms"] = list(reparent_arms(native, direct=True))
    result["machineReentry"] = list(machine_reentry(native))
    result["childClipReentry"] = list(child_clip_reentry(native))
    result["deferredStates"] = list(deferred_states(native))
    result["switchOverlays"].extend(selected_machines(native, mixed=True, overlay=True))
    result["commonChildren"] = list(common_child(native))
    result["commonExits"] = list(common_child(native, branch_exit=True))
    result["commonPairs"] = list(common_pairs(native))
    result["innerArms"] = list(parallel_arms(native, inner=True)) + list(parallel_arms(native, mixed=True, inner=True))
    result["wrapperAliases"] = list(parallel_arms(native, mixed=True, latch=True, alias=True))
    result["directSiblings"] = list(parallel_arms(native, shared=True, direct=True))
    result["siblingClips"] = list(parallel_arms(native, clip_sibling=True))
    result["clipHandoffs"] = list(clip_handoffs(native))
    result["sharedGroups"] = list(parallel_arms(native, inner=True, borrow_group=True))
    result["nestedMachines"].extend(selected_machines(native))
    result["nestedMachines"].extend(selected_machines(native, mixed=True))
    result["selectedLadders"] = list(selected_machines(native, mixed=True, ladders=True))
    result["selectorChoices"] = list(selector_choices(native))
    result["fixedTriples"] = list(fixed_triples(native))
    result["sharedSelectors"] = list(shared_selectors(native))
    result["sharedMachineSelectors"] = list(shared_machine_selectors(native))
    result["syncedPairs"] = list(synced_pairs(native))
    result["overlapLadders"] = [v for layout in ("single", "mixed")
                                for v in selected_machines(native, mixed=True, ladders=True, ladder_exit=layout)]
    result["nestedMachines"].extend(native_shared_drives.nested_vectors(native))
    write_groups(output, result, ("graphs", "machineTrees"))
    from native_blender import vectors as blenders, overlay_vectors, mask_vectors
    result["blenders"] = list(blenders(native))
    result["blenders"].extend(overlay_vectors(native))
    result["maskedBindings"] = list(mask_vectors(native))
    import native_noncyclic
    result["blenders"].extend(native_noncyclic.blenders(native))
    result["graphs"].extend(native_noncyclic.graphs(native))
    result["graphs"].extend(native_noncyclic.special_modes(native))
    result["machineTrees"].extend(native_noncyclic.trees(native))
    import native_marker_order
    result["blenders"].extend(native_marker_order.blenders(native))
    result["graphs"].extend(native_marker_order.graphs(native))
    from native_tree import vectors as trees, overlay_vectors as tree_overlays, master_vectors, nested_deltas, slow_masters
    result["trees"] = list(trees(native))
    result["trees"].extend(tree_overlays(native))
    result["trees"].extend(master_vectors(native))
    result["slowMasters"] = list(slow_masters(native))
    from native_tree import parent_vectors
    result["activeParents"] = list(parent_vectors(native))
    result["trees"].extend(nested_deltas(native))
    from native_tree import cyclic_vectors, jump_vectors, split_attacks, moving_attacks, single_children, compass_paths
    result["singleChildren"] = list(single_children(native))
    result["compassPaths"] = list(compass_paths(native))
    result["cyclicTrees"] = list(cyclic_vectors(native))
    result["cyclicDurations"] = list(cyclic_vectors(native, bound_duration=True))
    result["jumpTrees"] = list(jump_vectors(native))
    import native_switch
    result["boneSwitch"] = list(native_switch.vectors(native))
    result["switchTrees"] = list(native_switch.trees(native))
    result["switchPaths"] = list(native_switch.paths(native))
    result["selectorSwitches"] = list(native_switch.paths(native, nested=True))
    result["repeatedMachines"] = list(selected_machines(native, mixed=True, repeated=True))
    result["machineHands"] = list(parallel_arms(native, mixed=True, switch=True, hands=True))
    for layout in ("selected", "masked", "shared", "sharedBase", "dual"):
        result["machineHands"].extend(selected_machines(native, mixed=True, hands=layout))
    import native_selectors
    native_selectors.forward_outputs(native)
    result["selectorBindings"] = list(native_selectors.bindings(native, args.stock))
    result["selectorTrees"] = list(native_selectors.trees(native))
    result["maskedPaths"] = list(native_selectors.masked_paths(native))
    result["syncPaths"] = list(native_selectors.synchronized_paths(native))
    result["sharedLadders"] = list(native_selectors.shared_ladders(native))
    result["splitAttacks"] = list(split_attacks(native))
    result["movingAttacks"] = list(moving_attacks(native))
    result["movingAttacks"].extend(moving_attacks(native, nested=True))
    result["selectorMachines"] = list(native_selectors.machines(native))
    write_groups(output, result)
    output.write(b"}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("exe", type=Path)
    parser.add_argument("dll", type=Path)
    parser.add_argument("--bank", type=Path, help="Also compare every key and an interior sample per interval")
    parser.add_argument("--legs", type=Path, help="Leg probe definitions for additional --bank IK comparisons")
    parser.add_argument("--stock", type=Path, help="Check embedded vs cached motion in Skyrim - Animations.bsa")
    cache = Path(os.environ.get("XDG_CACHE_HOME") or Path.home() / ".cache")
    parser.add_argument("--scratch", type=Path, default=cache / "hksim",
                        help="Directory for auto-removed comparison streams (default: %(default)s)")
    args = parser.parse_args()
    if args.legs and not args.bank:
        parser.error("--legs requires --bank")
    if not __debug__:
        raise RuntimeError("Run without -O: fixture invariants must be checked")
    args.scratch.mkdir(parents=True, exist_ok=True)
    native = Native(args.exe)
    with tempfile.TemporaryFile(dir=args.scratch) as stream:
        collect(native, args, stream)
        stream.seek(0)
        subprocess.run(["dotnet", str(args.dll), "--verify-native"], check=True, stdin=stream)
    if args.bank:
        with tempfile.TemporaryFile(dir=args.scratch) as stream:
            bank_samples(native, args.bank, stream)
            stream.seek(0)
            subprocess.run(["dotnet", str(args.dll), "--verify-bank", str(args.bank)], check=True, stdin=stream)
