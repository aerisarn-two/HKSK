"""Stock spline subtrees: equip, stagger and reverse Riekling locomotion."""
import base64
import json
import struct
from unicorn import UC_HOOK_CODE
from unicorn import x86_const as x
from native_annotations import annotations, array, event_ids, install
from native_blender import bind_reals
from native_machine import STUB, graph_nodes
from native_spline import reference, relocate
from native_tracks import Tracks, CHARACTER, CONTEXT
from native_tree import blender_node
from reference_audit import inspect


def character_mask(raw, name):
    """Resolve the character's pointer word independently of the behavior slot."""
    start, objects, links = inspect(raw)
    character, = (i for i, t in objects.items() if t == "hkbCharacterData")
    names = array(raw, start, links, links[character+152]+80, 8)
    slot, = (i for i, p in enumerate(names) if raw.startswith(name.encode()+b"\0", start+links[p]))
    values = links[character+128]
    index, = struct.unpack_from("<i", raw, start+links[values+16]+4*slot)
    mask = links[links[values+48]+8*index]
    assert objects[mask] == "hkbBoneWeightArray"
    weights = [struct.unpack_from("<f", raw, start+p)[0] for p in array(raw, start, links, mask+48, 4)]
    assert (slot, index, len(weights), weights.count(1)) == {
        "LeftArm": (16, 6, 99, 27), "RightArm": (22, 12, 99, 27), "HeadPartsBlend": (0, 0, 41, 4)
    }[name]
    return slot, index, weights


def bind_mask(native, graph, root, local, slot, variant, weights, *, insert=None):
    """ADBA30 copies a cached child's property through its saved member path."""
    from native_recovery import mask_registries
    u, put = native.u, native.movement.put
    a = 0x1064000 if insert is None else 0x13d000
    u.mem_write(a, bytes(0xc00))  # graph_nodes owns the clip binding table at 13DF00
    mask_registries(native, a+1024)
    mask, bindings = a+1280, a+2048
    n = len(weights)
    put(mask+48, f"QII{n}f", mask+64, n, n, *weights)
    character, = struct.unpack("<Q", u.mem_read(CHARACTER+0x140, 8))
    put(character+128, "Q", a)
    put(a+16, "QII", a+64, slot+1, slot+1)
    put(a+48, "QII", a+192, variant+1, variant+1)
    put(a+64+slot*4, "i", variant)
    put(a+192+variant*8, "Q", mask)
    put(graph+0x630, "QII", a+320, local+1, local+1)
    put(a+324+6*local, "B", 5)
    put(graph+0xd0, "Q", a+448)
    put(a+464, "QII", a+512, local+1, local+1)
    put(a+512+local*4, "i", slot)
    if insert is None:
        desc = root+512
        put(root+24, "QII", a+640, 1, 1)
        put(a+640, "Q", desc)
    else:
        desc, position = insert
        original, = struct.unpack("<Q", u.mem_read(desc+16, 8))
    put(desc, "Q", native.base+0x19de0e8)
    put(desc+16, "Q", bindings)
    put(desc+40, "B", 1)
    put(bindings+16, "QIIi", bindings+64, 1, 1, -1)
    put(bindings+64, "Q", native.base+0x19d35c8)
    put(bindings+64+28, "ibB", local, -1, 1)
    native.call(0xaffaf0, bindings, desc)
    if insert is not None:
        # Keep the existing cached child and insert the resolved pointer
        # among its scalar bindings before ADBA30 walks the full array.
        data, count = struct.unpack("<QI", u.mem_read(original+16, 12))
        assert 0 <= position <= count <= 3
        start = data+40*position
        u.mem_write(start+40, bytes(u.mem_read(start, 40*(count-position))))
        u.mem_write(start, bytes(u.mem_read(bindings+64, 40)))
        put(original+24, "II", count+1, count+1)
        put(desc+16, "Q", original)
    return mask


def samples(native, assets, stream, kind):
    behavior_name, root_name, bones, count, parameters = {
        "staff": ("0_master", "MagicAndStaffLeftHandChangeForceEquip", 99, 3, (0, -.375, -1, -.8, 0)),
        "sabrecat": ("quadrupedbehavior", "StaggerBackBlend_SabreCat", 64, 3, (.25, .75, 1, .5, .125)),
        "twohand": ("staggerbehavior", "2HM_StaggerBack_Blend", 99, 5, (1, .875, .625, .375, .125)),
        "right": ("rieklingbehavior", "Blend_MT_Right", 86, 4, (100, 210, 350, 240, 150)),
        "switch": ("0_master", "MLh_Equip_SneakStanding_BoneSwitch", 99, 2, (0,)*5),
        "leftMask": ("weapequip", "1HMForceEquip_MagicBlend", 99, 2, (0,)*5),
        "rightMask": ("weapequip", "H2H_Staff_EquipBlend", 99, 2, (0,)*5),
        "headMask": ("dwarvenspiderbehavior", "Attack_SpinBlend", 41, 2, (0,)*5),
    }[kind]
    rig, behavior = assets["skeleton"], assets[behavior_name]
    start, objects, links = inspect(behavior)
    ids = event_ids(behavior, start, objects, links)
    def entries(field, stride):
        return array(behavior, start, links, field, stride)
    def read(field, fmt):
        return struct.unpack_from("<"+fmt, behavior, start+field)
    def text(field):
        return behavior[start+links[field]:].split(b"\0", 1)[0].decode()
    switch = kind == "switch"
    masked = kind.endswith("Mask")
    generator = "BSBoneSwitchGenerator" if switch else "hkbBlenderGenerator"
    saved, = (i for i,t in objects.items() if t == generator and text(i+56) == root_name)
    data, = (i for i,t in objects.items() if t == "hkbBehaviorGraphData")
    f = Tracks(native, reference(rig, bones))
    u, put = native.u, f.put
    graph, root, group, queue = 0x131000, 0x138000, 0x138410, 0x137000
    clips = [0x13c010+i*0x210 for i in range(count)]
    f.graph([root])
    put(STUB+32, "Q", native.machine_scratch)
    put(STUB+48, "B", 0)
    put(CHARACTER+0x80, "Q", queue)
    put(queue, "QI", queue+64, 64)
    put(CHARACTER+0x22, "h", -1)
    put(CHARACTER+0x140, "Q", 0x139c00)
    put(0x139ca8, "f", 1)
    graph_nodes(native, graph, [root], clips, [0]*count, True, [(1,1,[])]*count, [], True)
    flags = [read(i,"I")[0] for i in entries(data+64, 4)]
    put(graph+0x640, "QII", 0x1060000, len(flags), len(flags))
    put(0x1060000, f"{len(flags)}I", *flags)
    files = [rig, behavior]
    arms = {}
    def blend(node, source, children):
        descriptors = [links[p] for p in entries(source+96, 8)]
        assert len(children) == len(descriptors)
        arms[node] = children
        blender_node(native, node, children, read(source+90, "H")[0], [1]*len(children))
        u.mem_write(node+72, behavior[start+source+72:start+source+93])
        for i, desc in enumerate(descriptors):
            target = node+384+128*i
            put(target+64,"ff", *read(desc+64, "ff"))
            if desc+56 in links:
                weights = [read(p,"f")[0] for p in entries(links[desc+56]+48, 4)]
                mask = 0x1062000+i*1024
                put(target+56, "Q", mask)
                put(mask+48, "QII", mask+80, len(weights), len(weights))
                put(mask+80, f"{len(weights)}f", *weights)
        return [links[d+48] for d in descriptors]
    if switch:
        import native_switch
        desc, = (links[p] for p in entries(saved+88, 8))
        binding, = entries(links[desc+16]+16, 40)
        assert text(binding) == "spBoneWeight" and read(binding+28, "ibb") == (5, -1, 1)
        assert text(links[links[data+120]+64]+5*8) == "LeftArm"
        assert read(links[desc+56]+56, "i") == (1,)
        sources = [links[saved+80], links[desc+48]]
        arms[root] = clips
        native_switch.install(native, root, clips, [character_mask(assets["defaultmale"], "LeftArm")[2]])
        put(root+48, "Q", *read(saved+48, "Q"))
    elif kind == "staff":
        staff, nested = blend(root, saved, [clips[0], group])
        sources = [staff, *blend(group, nested, clips[1:])]
    else:
        sources = blend(root, saved, clips)
    if not switch and not masked:
        words, _ = bind_reals(put, graph, [group if kind == "staff" else root], [[0x4c]])
    for i, (clip, source) in enumerate(zip(clips, sources, strict=True)):
        assert objects[source] == "hkbClipGenerator"
        raw = assets[text(source+72).split("\\")[-1][:-4].lower()]
        files.append(raw)
        binding = relocate(native, raw, 0x1070000+0x10000*i)
        put(0x13e100-384+64*i+16, "Q", binding)
        install(put, i, annotations(raw, ids))
        put(clip+88, "6f", *read(source+88, "6f"))
        put(clip+114, "BB", *read(source+114, "BB"))
        if source+80 in links:
            cues = entries(links[source+80]+16, 32)
            array_at = 0x13e800+256*i
            put(array_at+24, "I", len(cues))
            for j, cue in enumerate(cues):
                assert cue+16 not in links
                u.mem_write(array_at+64+32*j, behavior[start+cue:start+cue+32])

    if switch:
        files.append(assets["defaultmale"])
    if masked:
        files.append(assets["dwarvenspidercenturion" if kind == "headMask" else "defaultmale"])
        desc = links[links[saved+96]+8]
        binding, = entries(links[desc+16]+16, 40)
        local, bit, source = read(binding+28, "ibb")
        assert text(binding) == "boneWeights" and (bit, source) == (-1, 1)
        prop = text(links[links[data+120]+64]+local*8)
        assert prop == {"leftMask": "LeftArm", "rightMask": "RightArm", "headMask": "HeadPartsBlend"}[kind]
        registers = [native.base+p for p in (0x3270910, 0x3260f70)]
        saved_reg = [bytes(u.mem_read(p, 8)) for p in registers]
        mask = bind_mask(native, graph, root, local, *character_mask(files[-1], prop))
    events, updates, rows = [], [], []
    def dispatch(u, address, size, data):
        events.append(struct.unpack("<i", u.mem_read(u.reg_read(x.UC_X86_REG_R8), 4))[0])
    def update(u, address, size, data):
        index = clips.index(u.reg_read(x.UC_X86_REG_RCX))
        delta, = struct.unpack("<f", struct.pack("<I", u.reg_read(x.UC_X86_REG_XMM2) & 0xffffffff))
        updates.append((index, delta))
    hook = u.hook_add(UC_HOOK_CODE, dispatch, begin=native.base+0xacfc70, end=native.base+0xacfc70)
    step_hook = u.hook_add(UC_HOOK_CODE, update, begin=native.base+0xae8210, end=native.base+0xae8210)
    try:
        for step in range(91):
            value = parameters[min(step//18,4)]
            if not switch and not masked:
                put(words, "f", value)
            if not step:
                put(CONTEXT+8, "Q", graph)
                native.call(0xadba30, root, CONTEXT)
                if masked:
                    assert struct.unpack("<Q", u.mem_read(root+512+56, 8)) == (mask,)
                native.call(0xad20d0 if switch else 0xb018b0, root, CONTEXT)
                native.call(0xb29f40, graph, CONTEXT)
                put(CONTEXT+8, "Q", 0)
            else:
                native.call(0xadae70, rdx=CONTEXT, r8=CHARACTER, xmm0=1/30, limit=200000)
            array_at, = struct.unpack("<Q", u.mem_read(graph+0x98, 8))
            records, count = struct.unpack("<QI", u.mem_read(array_at, 12))
            assert 2 <= count <= 5
            inputs, job = 0x13a000, 0x13a100
            outputs, clocks = {}, []
            u.mem_write(0x1040000, bytes(0xa000))
            native.offset(0)
            for j in range(count):
                record = records+144*j
                node, = struct.unpack("<Q", u.mem_read(record+0x58, 8))
                output = 0x1040000+0x2000*j
                f.output(output)
                if node in clips:
                    clocks.append([clips.index(node), *struct.unpack("<ff", u.mem_read(node+240, 8))])
                    native.call(0xae87d0, node, CONTEXT, 0, output, limit=400000)
                else:
                    pointers = [outputs[c] for c in arms[node] if c in outputs]
                    put(inputs, f"{len(pointers)}Q", *pointers)
                    native.call(0xbb35e0 if switch else 0xb01df0, node, CONTEXT, inputs, output, limit=400000)
                outputs[node] = output
            assert node == root and 1 <= len(clocks) <= 3
            clock = struct.unpack("<ff5x?", u.mem_read(record+64, 14))
            points = [struct.unpack("<if", u.mem_read(record+8*j, 8))
                      for j in range(u.mem_read(record+76, 1)[0])]
            put(job+72, "QQ", CONTEXT, output)
            native.call(0xacdd80, 0, job)
            local = base64.b64encode(u.mem_read(output+176, 48*bones)).decode()
            rows.append([value, clocks, clock, events.copy(), local, points, updates.copy()])
            events.clear()
            updates.clear()
    finally:
        u.hook_del(hook)
        u.hook_del(step_hook)
        if masked:
            for pointer, original in zip(registers, saved_reg):
                u.mem_write(pointer, original)
    stream.write(json.dumps([kind, [base64.b64encode(raw).decode() for raw in files], rows],
                            allow_nan=False).encode()+b"\n")
