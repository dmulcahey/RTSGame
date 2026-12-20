"""Create the editable CU-N03 Cutwater master in a blank Blender 5.3 scene.

+X starboard, +Y bow, +Z up, metres. The origin rides the waterline. The
unchanged CutwaterGun prefab traverses on the flat race, separate from the
shell. CU-N05 shows the dark inner return, crown and access plate in profile.
All collections share the station table. No export, camera or lighting
work belongs here. Call build() once in the authoring copy.
"""

from __future__ import annotations

import math
from typing import NamedTuple, Sequence

import bpy
from mathutils import Vector


def point(x: float, y: float, z: float) -> Vector:
    return Vector((x, y, z))


X = point(1, 0, 0)
Y = point(0, 1, 0)
Z = point(0, 0, 1)
BEARING = point(0, 2.37, 1.15)


class Finish(NamedTuple):
    name: str
    rgb: str
    roughness: float
    metal: float = 0.
    emission: int = 0

    def make(self) -> bpy.types.Material:
        key = f"P_{self.emission:02X}{self.rgb}_{self.name}"
        mat = bpy.data.materials.new(key)
        if mat.name != key:
            raise ValueError(f"A clean material library is required for {key}")
        shader = mat.node_tree.nodes.get("Principled BSDF")
        if shader is None:
            raise ValueError("Missing Principled BSDF")
        rgb = [i / 255 for i in bytes.fromhex(self.rgb)]
        linear = tuple(c / 12.92 if c <= .04045 else ((c + .055) / 1.055) ** 2.4
                       for c in rgb)
        rgba = (*linear, 1.)
        mat.diffuse_color = rgba
        mat.roughness = self.roughness
        mat.metallic = self.metal
        bsdf = shader.inputs
        bsdf["Base Color"].default_value = rgba
        bsdf["Roughness"].default_value = self.roughness
        bsdf["Metallic"].default_value = self.metal
        if self is PANE:
            # Thin, laminated glazing over a genuine cabin. The game uses
            # its own shared RidgeGlass surface and this pane's coating tint.
            bsdf["IOR"].default_value = 1.48
            bsdf["Transmission Weight"].default_value = .74
            bsdf["Alpha"].default_value = .65
            mat.diffuse_color = (*linear, .65)
        elif self.emission:
            bsdf["Emission Color"].default_value = rgba
            bsdf["Emission Strength"].default_value = self.emission / 128.
        return mat


# Swatches are sRGB. Use the same names in each LOD. The shared Works
# shader supplies fine grain, pitting, oxide, waterline fouling and relief.
PORCELAIN = Finish("Porcelain", "ECE5D9", .30, .09)
PEARL = Finish("Pearl", "E1DBCE", .32, .11)
CROWN = Finish("Crown", "F6F1E5", .28, .09)
DOVE = Finish("Dove", "CFCABD", .38, .11)
CHALK = Finish("Chalk", "DAD6CB", .34, .10)
REVEAL = Finish("Return", "A8A79F", .44, .19)
INTAKE = Finish("Intake", "4D5052", .53, .32)
BILGE = Finish("Bilge", "21272E", .35, .30)
CHINE = Finish("Chine", "303237", .37, .32)
RUBBER = Finish("Gasket", "161A20", .54, .04)
GAP = Finish("Cavity", "0F1319", .68, .04)
STEEL = Finish("Steel", "656869", .31, .70)
LIP = Finish("Nickel", "A6A6A0", .26, .74)
WORN = Finish("Seal", "867663", .66, .15)
PRIMER = Finish("Primer", "66503C", .62, .18)
INK = Finish("DeepBlue", "0C2240", .31, .22)
EDGE = Finish("Marine", "163D70", .24, .28)
COBALT = Finish("Cobalt", "1D55A2", .20, .38)
PANE = Finish("Laminate", "2757A1", .075)
FABRIC = Finish("Upholstery", "253442", .76)
SCREEN = Finish("Receiver", "236D9B", .25, .14, 41)
TELLTALE = Finish("Telltale", "F9C884", .22, .18, 89)


def normal(loop: Sequence[Vector]) -> Vector:
    base = loop[0]
    area = Vector((0., 0., 0.))
    for i in range(1, len(loop) - 1):
        area += (loop[i] - base).cross(loop[i + 1] - base)
    if area.length_squared < 1.e-18:
        raise ValueError(f"Degenerate panel {loop}")
    return area.normalized()


def mean(loop: Sequence[Vector]) -> Vector:
    return sum(loop, Vector((0., 0., 0.))) / len(loop)


def ortho(direction: Vector) -> tuple[Vector, Vector]:
    n = direction.normalized()
    u = n.cross(X if abs(n.x) < .75 else Y).normalized()
    return u, n.cross(u)


class Part:
    """Editable grouped face sets. Flat sheets retain their true hard edges."""

    def __init__(self, name: str, collection: bpy.types.Collection | None,
                 library: dict[Finish, bpy.types.Material],
                 bevel: float = 0., edges: bool = False) -> None:
        if edges and bevel:
            raise ValueError("The measured joint belongs on a planar sheet")
        self.name = name
        self.collection = collection
        self.library = library
        self.bevel = bevel
        self.edges = edges
        self.verts: list[Vector] = []
        self.faces: list[tuple[int, ...]] = []
        self.colours: list[Finish] = []

    def _face(self, face: Sequence[int], coat: Finish, outside: Vector) -> None:
        if self.edges and len(face) != 4:
            raise ValueError("Expected one uninterrupted plate quad")
        n = normal([self.verts[i] for i in face])
        self.faces.append(tuple(reversed(face)) if n.dot(outside) < 0 else tuple(face))
        self.colours.append(coat)

    def sheet(self, points: Sequence[Vector], coat: Finish, outside: Vector) -> None:
        start = len(self.verts)
        self.verts.extend(points)
        self._face(range(start, len(self.verts)), coat, outside)

    def block(self, p: Sequence[Vector], q: Sequence[Vector], coat: Finish,
              side: Finish | None = None, back: Finish | None = None) -> None:
        """Close a convex extrusion. p and q trace corresponding end rings."""
        n = len(p)
        if n < 3 or n != len(q):
            raise ValueError("Mismatched extrusion rings")
        start = len(self.verts)
        self.verts.extend(p)
        self.verts.extend(q)
        delta = mean(q) - mean(p)
        self._face(range(start, start + n), back or coat, -delta)
        self._face(range(start + n, start + 2 * n), coat, delta)
        # Adjacent sides use the winding fixed for the front ring.
        sign = 1 if normal(q).dot(delta) > 0 else -1
        for i, a in enumerate(p):
            j = (i + 1) % n
            direction = (p[j] - a).cross(q[i] - a) * sign
            self._face((start+i, start+j, start+n+j, start+n+i),
                       side or coat, direction)

    def relief(self, loop: Sequence[Vector], offset: Vector, coat: Finish,
               flank: Finish | None = None) -> None:
        self.block(loop, [p + offset for p in loop], coat, flank)

    def box(self, c: Vector, dimensions: tuple[float, float, float],
            coat: Finish, side: Finish | None = None) -> None:
        w, l, h = dimensions
        u, v = X*(.5*w), Y*(.5*l)
        self.slab(c, u, v, Z*(.5*h), coat, side)

    def slab(self, c: Vector, u: Vector, v: Vector, w: Vector,
             coat: Finish, side: Finish | None = None) -> None:
        base = c - w
        self.relief([base-u-v, base+u-v, base+u+v, base-u+v], 2*w, coat, side)

    def beam(self, a: Vector, b: Vector, width: float, height: float,
             coat: Finish, up: Vector = Z) -> None:
        length = b - a
        n = length.normalized()
        u = n.cross(up)
        if u.length_squared < 1.e-8:
            u, _ = ortho(n)
        else:
            u.normalize()
        self.slab((a + b)*.5, u*(width*.5), n.cross(u)*(height*.5),
                  length*.5, coat)

    def rod(self, a: Vector, b: Vector, radius: float, coat: Finish,
            count: int = 8, end_radius: float | None = None) -> None:
        u, v = ortho(b - a)
        circle = [u*math.cos(i*math.tau/count) + v*math.sin(i*math.tau/count)
                  for i in range(count)]
        self.block([a + d*radius for d in circle],
                   [b + d*(end_radius or radius) for d in circle], coat)

    def finish(self) -> None:
        if not self.faces or self.collection is None:
            return
        name = f"{self.collection.name}.{self.name}"
        mesh = bpy.data.meshes.new(name)
        mesh.from_pydata(self.verts, [], self.faces)
        slots: dict[Finish, int] = {}
        for paint in self.colours:
            if paint not in slots:
                if paint not in self.library:
                    self.library[paint] = paint.make()
                slots[paint] = len(slots)
                mesh.materials.append(self.library[paint])
        for facet, paint in zip(mesh.polygons, self.colours, strict=True):
            facet.material_index = slots[paint]
        if mesh.validate(verbose=True):
            raise ValueError(f"Invalid mesh data in {name}")
        mesh.update()
        obj = bpy.data.objects.new(name, mesh)
        self.collection.objects.link(obj)
        if self.edges:
            obj["ridge_edges"] = True
        if self.bevel:
            bevel = obj.modifiers.new("Folded edge", "BEVEL")
            bevel.limit_method = 'ANGLE'
            bevel.angle_limit = math.radians(24)
            bevel.width = self.bevel
            bevel.segments = 1
            bevel.use_clamp_overlap = True


class Frame(NamedTuple):
    station: float
    half_beam: float
    chine: float
    shoulder: float
    sheer: float
    flat: float
    draft: float
    inner: float = 0.

    def section(self, s: int) -> tuple[Vector, ...]:
        """Chine, boot stripe, upper knuckle, deck edge, centre or bow throat."""
        y, w, z, a, b, flat, _, inner = self
        scale = min(1., (w - flat)/.23, (a - z)/.39)
        return (point(s*w, y, z),
                point(s*(w - .027*scale), y, z + .145*scale),
                point(s*(w - .098*scale), y, a),
                point(s*flat, y, b), point(s*inner, y, b))


# The last two metres have two genuinely separated forefeet. The waterline
# continues along both inner returns to the armoured crossbeam at station 3.53.
HULL = (
    Frame(-5.75, 1.652, .287, .680, .745, 1.355, -.490),
    Frame(-5.27, 1.869, .304, .795, .855, 1.544, -.712),
    Frame(-4.12, 1.989, .331, .813, .884, 1.642, -.789),
    Frame(-3.47, 2.000, .343, .810, .866, 1.647, -.826),
    Frame(-2.25, 1.986, .361, .787, .844, 1.632, -.837),
    Frame(-1.08, 1.954, .382, .790, .863, 1.595, -.810),
    Frame(-.43, 1.923, .400, .811, .938, 1.431, -.785),
    Frame( .85, 1.805, .407, .855, 1.024, 1.370, -.736),
    Frame(2.48, 1.551, .412, .822, 1.047, 1.153, -.638),
    Frame(3.53, 1.265, .396, .654, .852, 1.026, -.539),
)
FORK = (
    HULL[-1]._replace(inner=.410),
    Frame(4.25, 1.086, .375, .555, .696, .868, -.295, .480),
    Frame(5.12,  .865, .350, .443, .522, .762,  .004, .581),
    Frame(5.75,  .703, .341, .389, .413, .664,  .290, .621),
)


def sample(q: Sequence[Vector], u: float, v: float) -> Vector:
    return q[0].lerp(q[1], u).lerp(q[3].lerp(q[2], u), v)


def trace(q: Sequence[Vector], uv: Sequence[tuple[float, float]]) -> list[Vector]:
    return [sample(q, u, v) for u, v in uv]


def connect(part: Part, lo: Sequence[Vector], hi: Sequence[Vector],
            coat: Finish, out: Vector) -> None:
    for i, p in enumerate(lo):
        j = (i+1) % len(lo)
        part.sheet([p, lo[j], hi[j], hi[i]], coat, out)


def window(part: Part, q: Sequence[Vector], uv: Sequence[tuple[float, float]],
           direction: Vector, inset: float, enamel: Finish) -> list[Vector]:
    """Pierce a face, folding its perimeter into a real shaded recess."""
    opening = trace(q, uv)
    rear = [p - direction*inset for p in opening]
    connect(part, q, opening, enamel, direction)
    c = mean(rear + opening)
    for i, a in enumerate(opening):
        j = (i + 1) % len(opening)
        part.sheet([a, opening[j], rear[j], rear[i]],
                   REVEAL if i == 0 else INTAKE, c - a)
    part.sheet(rear, GAP, direction)
    return rear


class Vessel:
    def __init__(self, lod: int, library: dict[Finish, bpy.types.Material], catalogue) -> None:
        # Keep the original near/command sections and interpolate down to the
        # reviewed ten-sided race. Fewer sides would cut into the .685 m shoe.
        gaps = max(1, catalogue.count("Cutwater")-2)
        self.race_sections = 36 if lod == 0 else max(10, 20-round(10*(lod-1)/gaps))
        self.near, self.far = lod == 0, lod >= 2
        self.parts: list[Part] = []
        self.library = library
        self.hull = self.collection(f"Cutwater_LOD{lod}") if lod in catalogue.levels("Cutwater") else None
        self.glass = self.collection(f"CutwaterGlass_LOD{lod}") if lod in catalogue.levels("CutwaterGlass") else None
        self.body = self.part("Laminated shell")
        self.panels = self.part("Folded armor", edges=not self.far)
        self.trim = self.part("Flush rails")
        self.details = self.part("Locks and drains")
        self.folds = self.part("Covers", bevel=.004 if self.near else 0)
        self.recess = self.part("Port and starboard galleries")
        self.seals = self.part("Seals")
        self.panes = self.part("Optical panes", glass=True)
        self.deckhouse = self.part("Cabin")
        self.seats = self.part("Watch", bevel=.013 if self.near else 0)

    @staticmethod
    def collection(name: str) -> bpy.types.Collection:
        c = bpy.data.collections.new(name)
        bpy.context.scene.collection.children.link(c)
        return c

    def part(self, name: str, *, bevel: float = 0., edges: bool = False,
             glass: bool = False) -> Part:
        part = Part(name, self.glass if glass else self.hull, self.library, bevel, edges)
        self.parts.append(part)
        return part

    def make(self) -> None:
        for s in (-1, 1):
            self.skin(s)
            self.gallery(s)
            self.helm(s)
        self.transom()
        self.canopy()
        self.race()
        for p in self.parts:
            p.finish()

    def skin(self, s: int) -> None:
        side = X*s
        for fore, frames in ((False, HULL), (True, FORK)):
            for i, (a, b) in enumerate(zip(frames, frames[1:])):
                p, q = a.section(s), b.section(s)
                # Leave the grille and the shoulder slit open in the panels
                # instead of drawing a black sticker over the side shell.
                belt = [p[0], q[0], q[1], p[1]]
                plank = [p[1], q[1], q[2], p[2]]
                cheek = [p[2], q[2], q[3], p[3]]
                crown = [p[3], q[3], q[4], p[4]]
                self.body.sheet(belt, CHALK, side)
                if not fore and i == 6:
                    self.inlet(s, plank, cheek)
                else:
                    if not fore and i == 1:
                        self.intake(s, plank)
                    else:
                        piece = self.panels if not fore and i in (0, 3, 5, 7, 8) else self.body
                        piece.sheet(plank, DOVE if i in (3, 5) else PEARL, side)
                    self.body.sheet(cheek, PEARL if i in (5, 7) else PORCELAIN, side + Z)
                    if not fore and i == 7 and not self.far:
                        self.hatch(s, [p[0],q[0],q[2],p[2]], cheek)
                lid = self.body if self.far or (not fore and i in (3, 4, 5)) else self.panels
                lid.sheet(crown, CHALK if i in (0, 3, 4) else PORCELAIN, Z)

                if not self.far and not fore and i in (2, 5, 7, 8):
                    # A shallow control joint continues round the whole chine.
                    for a0, b0 in zip(p[:3], p[1:4]):
                        self.trim.beam(a0+side*.0005, b0+side*.0005,
                                       .013 if self.near else .021,.009,REVEAL,Y)
                    if self.near and i in (2,5,7):
                        self.fastener(p[1]+side*.003+Y*.045, side, .019)
                if not fore and i in (6,7,8) and not self.far:
                    self.foredeck(s, crown, i)
                if fore and not self.far and i != 2:
                    self.trim.beam(p[2],p[3],.014,.011,REVEAL,Y)
                    self.trim.beam(p[3],p[4],.014,.011,REVEAL,Y)

                def keel(f: Frame) -> tuple[Vector, Vector, Vector]:
                    w = f.half_beam
                    gap = f.inner if fore else 0.
                    # The shared break must use the same two offsets on
                    # both sides of the split, closing the dark lower keel.
                    width = w if f.station == HULL[-1].station else w - gap
                    h = f.chine - f.draft
                    return (point(s*(w - .074*width), f.station, f.chine - .52*h),
                            point(s*(w - .35*width), f.station, f.draft),
                            point(s*gap, f.station, f.draft))

                j, k, centre = keel(a)
                l, m, tip = keel(b)
                self.body.sheet([p[0], q[0], l, j], BILGE, side)
                self.body.sheet([j, l, m, k], CHINE, side - Z)
                self.body.sheet([k, m, tip, centre], RUBBER, -Z)
                if fore:
                    self.body.sheet([p[4], q[4], tip, centre], REVEAL, -side)
                    if i == len(FORK)-2:
                        self.body.sheet([*q, tip, m, l], LIP, Y)
                if not self.far:
                    a0 = p[0] + side*min(.0008, 2.0 - a.half_beam)
                    b0 = q[0] + side*min(.0008, 2.0 - b.half_beam)
                    self.trim.sheet([a0, b0, b0 + Z*.017, a0 + Z*.017], INTAKE, side)
                if self.near and (i in (1, 3, 4, 5, 7, 8) or fore):
                    self.weather(belt, side, i + 471*s, narrow=fore)
                if not fore and not self.far and i in (0, 3, 5, 7):
                    for u in (.12, .89):
                        loc = sample(belt, u, .55)
                        self.fastener(loc, side, .014)

        # A recessed crossbeam joins the two forefeet just behind the slit.
        y, h, bottom = HULL[-1].station, HULL[-1].sheer, HULL[-1].draft
        width = FORK[0].inner
        self.body.sheet([point(0,y,h), point(s*width,y,h),
                         point(s*width,y,bottom), point(0,y,bottom)], STEEL, Y)
        if not self.far:
            self.trim.box(point(s*width*.5, y+.01, h-.05), (width,.026,.092), DOVE)

    def fastener(self, p: Vector, n: Vector, size: float) -> None:
        if self.near:
            self.details.rod(p - n*.009, p + n*.007, size, STEEL, 6)
            self.details.rod(p + n*.007, p + n*.008, size*.5, INTAKE, 5)
        elif not self.far and size > .016:
            self.details.rod(p - n*.009, p + n*.007, size, STEEL, 5)

    def weather(self, q: Sequence[Vector], n: Vector, seed: int,
                narrow: bool = False) -> None:
        """Small localized chips only at edge contact. Surface noise stays in Works."""
        # The two sides weather independently. No dependence on global random state.
        for i in range(2 if narrow else 5):
            t = abs(seed * 127 + 41*i*i + 79*i + 3)
            u = .06 + (t % 97) / 110.
            v = .17 + ((t//17) % 13) * .014
            self.details.sheet([p + n*.0022 for p in trace(q, [
                (u-.018,v), (u+.004,v-.087), (u+.028,v+.045), (u-.011,v+.130)
            ])], WORN if t%3 else PRIMER, n)

    def intake(self, s: int, q: Sequence[Vector]) -> None:
        side = X*s
        uv = [(.065,.15),(.915,.08),(.862,.88),(.034,.84)]
        if self.far:
            connect(self.body, q, trace(q,uv), CHALK, side)
            self.body.sheet(trace(q,uv), INTAKE, side)
            return
        back = window(self.body, q, uv, side, .083, CHALK)
        for i in range(1, 5 if self.near else 4):
            v = i/(5 if self.near else 4)
            a, b = sample(back, 0, v), sample(back, 1, v)
            self.trim.beam(a+side*.052, b+side*.052, .025, .012, STEEL)
        if self.near:
            for i in range(1, 19):
                a, b = sample(back, i/19, 0), sample(back, i/19, 1)
                self.details.beam(a+side*.026,b+side*.026,.009,.015,INTAKE,side)

    def inlet(self, s: int, low: Sequence[Vector], high: Sequence[Vector]) -> None:
        """Trapezoidal air scoop wraps the cheek across the shoulder joint."""
        side = X*s
        a, b = sample(low,.329,.236), sample(low,.652,.24)
        c, d = sample(low,.784,1), sample(high,.886,.893)
        e, f = sample(high,.079,.893), sample(low,.185,1)
        lip = [a,b,c,d,e,f]
        for panel, coat in (
            ([low[0],low[1],b,a],DOVE), ([low[1],low[2],c,b],PEARL),
            ([low[0],a,f,low[3]],PEARL), ([high[0],f,e,high[3]],PORCELAIN),
            ([c,high[1],high[2],d],PORCELAIN), ([e,d,high[2],high[3]],PORCELAIN)):
            self.body.sheet(panel, coat, side+Z)
        into = side*.148 + Z*.112
        rear = [p-into for p in lip]
        self.recess.sheet(rear, GAP, side+Z)
        centre = mean(lip+rear)
        for i,p in enumerate(lip):
            j = (i+1)%len(lip)
            self.recess.sheet([p,lip[j],rear[j],rear[i]],
                              STEEL if i==0 else BILGE,centre-p)
        if self.far:
            return
        # The steel service tube stays behind the intake edge.
        k = f.lerp(a,.32) - into*.64
        l = c.lerp(b,.32) - into*.64
        self.trim.rod(k,l,.044,STEEL,10 if self.near else 5)
        self.trim.beam(e,d,.016,.023,INTAKE)
        self.trim.beam(f-into*.18,c-into*.18,.042,.035,RUBBER)
        if self.near:
            for i in (.12,.27,.73,.79):
                t = k.lerp(l,i)
                self.details.rod(t-Y*.014, t+Y*.014, .052, LIP)
            for i in range(6):
                t = f.lerp(c,(i+1)/7) - into*.75
                self.details.beam(t+Z*.024,t+Z*.083,.011,.012,STEEL,side)
            self.details.beam(rear[3],rear[4],.018,.015,LIP)
            for t in (f,c):
                self.fastener(t+side*.002,side,.015)

    def hatch(self, s: int, q: Sequence[Vector], cheek: Sequence[Vector]) -> None:
        side = X*s
        # A single lockable cover runs from the rub strip over the shoulder.
        uvs = [(.028,.098),(.967,.098),(.97,.177),(.775,1),(.054,1),(.024,.762)]
        cut = trace(q,uvs)
        seam = [p+side*.012 for p in cut]
        lid = [p.lerp(mean(cut),.051)+side*.026 for p in cut]
        self.trim.relief(cut,side*.012,INTAKE,STEEL)
        connect(self.trim,seam,lid,INTAKE,side)
        self.trim.sheet(lid,CHALK,side)
        back = trace(cheek,[(.110,.603),(.711,.615)])
        self.trim.sheet([seam[4],seam[3],back[1],back[0]],REVEAL,Z+side)
        self.trim.sheet([lid[4],lid[3],back[1]+Z*.008,back[0]+Z*.008],PEARL,Z+side)
        self.trim.beam(back[0]+Z*.005,back[1]+Z*.005,.011,.013,STEEL)
        if self.near:
            for u,v in ((.077,.199),(.130,.199),(.897,.180),(.753,.891),(.089,.869)):
                self.fastener(sample(q,u,v)+side*.026,side,.018)
            self.latch(sample(q,.038,.343)+side*.027,side)
            self.latch(sample(q,.89,.176)+side*.027,side)
            self.latch(sample(q,.116,.858)+side*.027,side)
            self.weather([lid[0],lid[1],lid[3],lid[4]],side,107*s)
            for num in (.17,.91):
                self.fastener(back[0].lerp(back[1],num)+Z*.01,Z,.016)

    def foredeck(self, s: int, deck: Sequence[Vector], i: int) -> None:
        # Slightly proud enamel covers flank the traverse. Keep the entire
        # .685 m recoil disc clear. The plates nearest the race follow the
        # chord of its well rather than intersecting the rim.
        pattern = {
            6:[(.57,.073),(.94,.084),(.94,.640),(.803,.753),(.59,.607)],
            7:[(.082,.093),(.918,.058),(.93,.228),(.502,.230),(.118,.348)],
            8:[(.04,.081),(.77,.081),(.840,.299),(.528,.340),(.045,.204)]
        }[i]
        bed = trace(deck,pattern)
        # Longitudinal stations have a constant transverse deck height.
        gutter = [p+Z*.003 for p in bed]
        lid = [p.lerp(mean(bed),.038)+Z*.012 for p in bed]
        connect(self.trim,gutter,lid,REVEAL,Z)
        self.trim.sheet(lid,CHALK if i==6 else PEARL,Z)
        self.trim.beam(deck[1],deck[2],.013,.008,REVEAL)
        if not self.near:
            return
        for j in (0,1,3):
            self.fastener(lid[j].lerp(mean(lid),.205),Z,.016 if i==6 else .011)
        if i==7:
            m = lid[0].lerp(lid[1],.205)
            self.details.beam(m,m+Y*.16,.041,.022,STEEL)
            self.details.beam(m+Z*.015,m+Z*.015+Y*.166,.022,.012,LIP)
        if i==6:
            c = mean(lid)
            self.details.box(c+Z*.009,(.188,.093,.031),REVEAL)
            self.details.box(c+Z*.025,(.126,.054,.013),BILGE)

    def latch(self, centre: Vector, side: Vector) -> None:
        self.details.slab(centre, Y*.064, Z*.036, side*.013, REVEAL, STEEL)
        self.details.slab(centre+side*.016, Y*.042, Z*.022, side*.005, INTAKE)
        self.details.rod(centre+side*.026-Y*.044,centre+side*.026+Y*.044,.010,LIP,6)
        for t in (-1,1):
            self.fastener(centre+side*.012+Y*(t*.052),side,.008)

    def transom(self) -> None:
        f = HULL[0]
        for s in (-1,1):
            p = f.section(s)
            y = f.station
            def tail(x: float,z: float) -> Vector:
                return point(s*x,y,z)
            edge = tail(.926*f.half_beam,f.chine-(f.chine-f.draft)*.52)
            floor = tail(.65*f.half_beam,f.draft)
            lower = [tail(0,f.draft),floor,edge,p[0],tail(0,f.chine)]
            corner = tail(f.flat,f.chine)
            self.body.sheet([corner,*p[:4]],DOVE,-Y)
            upper = [tail(0,f.chine),corner,p[3],p[4]]
            if self.far:
                self.body.sheet(lower,BILGE,-Y)
                self.body.sheet(upper,PEARL,-Y)
                continue
            # Through-hull outlet, fully inset. The jet axis emerges aft just
            # under the rub line. All fittings stay inside the transom plane.
            ring = [tail(.16,-.205),tail(.986,-.205),tail(1.254,-.070),
                    tail(1.254,.211),tail(.16,.211)]
            inset = [v+Y*.265 for v in ring]
            connect(self.body,lower,ring,BILGE,-Y)
            connect(self.body,ring,inset,CHINE,X*(-s))
            self.body.sheet(inset,GAP,-Y)
            a = tail(.74,.012)
            self.trim.rod(a+Y*.269, a+Y*.029, .185,STEEL,14 if self.near else 8,.169)
            self.trim.rod(a+Y*.033, a+Y*.027, .141,GAP,12 if self.near else 8)
            if self.near:
                for i in range(5):
                    x = a+X*(i-2)*.049+Y*.022
                    self.details.beam(x-Z*.102,x+Z*.102,.013,.009,INTAKE,Y)
                self.details.box(tail(1.081,.101)+Y*.084,(.147,.076,.141),INTAKE)
                self.details.box(tail(.290,.009)+Y*.104,(.066,.155,.337),RUBBER)

            # A horizontal air return over the jets. It sits behind folded
            # cheeks and a shadowed top edge rather than on the painted face.
            q = window(self.body,upper,[(.090,.240),(.812,.240),(.893,.707),(.171,.707)],
                       -Y,.114,CHALK)
            for v in (.204,.48,.756):
                k = sample(q,.006,v)
                l = sample(q,.994,v)
                self.trim.beam(k-Y*.061,l-Y*.061,.068,.023,STEEL)
            if self.near:
                for j in (0,1):
                    loc = sample(q,.235+.512*j,.50)-Y*.080
                    self.details.beam(loc-Z*.107,loc+Z*.107,.034,.027,INTAKE,X)
                # Small service lights are recessed and warm.
                self.details.box(tail(1.355,.519)+Y*.012,(.139,.020,.138),STEEL)
                self.details.box(tail(1.355,.519)+Y*.006,(.081,.010,.047),TELLTALE)
            self.vent(s)
        if not self.far:
            self.trim.box(point(0,-5.151,.878),(.200,.989,.061),DOVE)
            self.trim.box(point(0,-5.305,.916),(.121,.42,.017),STEEL)

    def vent(self, s: int) -> None:
        # The cooler shutters stand on flared sides and turn into a small
        # ramp at the tail, clear of the return behind the aft cabin hood.
        x = X*s
        a = [point(s*.099,-5.663,.775), point(s*1.369,-5.551,.754),
             point(s*1.416,-4.641,.819), point(s*.160,-4.272,.845)]
        b = [point(s*.161,-5.479,.919), point(s*1.231,-5.438,.924),
             point(s*1.262,-4.781,.987), point(s*.232,-4.606,1.004)]
        centre = mean(a+b)
        for i,p in enumerate(a):
            j = (i+1)%4
            self.body.sheet([p,a[j],b[j],b[i]], DOVE if i in (0,3) else PEARL,
                            (p+a[j]+b[i]+b[j])*.25-centre)
        rear = window(self.body,b,[(.117,.136),(.842,.125),(.859,.844),(.139,.904)],
                      Z,.072,CHALK)
        n = 8 if self.near else 4
        for i in range(n):
            t = i / n
            aa = sample(rear,.002,t)+Z*.033
            bb = sample(rear,.998,t)+Z*.033
            cc = sample(rear,.998,t+.8/n)+Z*.064
            dd = sample(rear,.002,t+.8/n)+Z*.064
            self.trim.relief([aa,bb,cc,dd],-Z*.008,INTAKE)
            if self.near:
                self.details.beam(cc,dd,.011,.014,STEEL)
        self.trim.beam(b[2],b[3],.034,.029,REVEAL)
        if self.near:
            for u in (.08,.932):
                for v in (.109,.925):
                    self.fastener(sample(b,u,v)+Z*.003,Z,.022)
            c = sample(b,.317,.049)
            self.details.beam(c,c+x*.331,.048,.022,INTAKE)
            self.details.rod(c+x*.031+Z*.018,c+x*.291+Z*.018,.012,LIP)
            self.folds.box(point(s*1.463,-5.045,.886),(.139,.462,.110),STEEL)
            self.details.box(point(s*1.463,-5.045,.943),(.106,.282,.018),GAP)
            for off in (-1,1):
                self.fastener(point(s*1.463,-5.045+off*.164,.946),Z,.022)

    def rear_hatch(self, s: int, end: Vector, back: Vector) -> None:
        q = [point(0,end.y,end.z),end,back,point(0,back.y,back.z)]
        d = (Z-Y).normalized()
        self.deckhouse.sheet(q,PEARL,d)
        if self.far:
            return
        # Rear service doors follow the thin break under the blade. Subtle
        # contrasting panels make the servicing direction visible from above.
        seam = trace(q,[(.032,.139),(.631,.152),(.865,.419),(.804,.793),(.094,.811)])
        centre = mean(seam)
        ring = [p+d*.012 for p in seam]
        surface = [p.lerp(centre,.046)+d*.023 for p in seam]
        connect(self.trim,seam,ring,INTAKE,d)
        connect(self.trim,ring,surface,STEEL,d)
        self.trim.sheet(surface,CHALK,d)
        self.trim.beam(q[0]+d*.005,q[3]+d*.005,.022,.013,REVEAL)
        if self.near:
            for i in (0,1,3,4):
                self.fastener(surface[i].lerp(centre,.193),d,.016)
            for v in (.23,.342,.454):
                k = sample(q,.710,v+.025)+d*.028
                l = sample(q,.301,v)+d*.028
                self.details.beam(k,l,.036,.022,REVEAL,d)
            a, b = surface[4].lerp(centre,.33),surface[3].lerp(centre,.33)
            self.details.beam(a,b,.052,.031,INTAKE,d)
            for t in (.180,.819):
                p = a.lerp(b,t)
                self.details.rod(p-X*.062+d*.017,p+X*.062+d*.017,.019,LIP)

    def gallery(self, s: int) -> None:
        side = X*s

        def at(y: float,z: float) -> Vector:
            return point(s*(1.820-.246*(z-.87)),y,z)

        # Continuous jambs carry the aft sweep into the machinery grille
        # and the leading edge right down onto the plated chine.
        outer = [at(y,z) for y,z in (
            (-4.190,.756),(-4.625,1.076),(-3.626,1.823),(-3.411,2.045),
            (-3.076,2.069),(-.536,.950),(-.360,.731))]
        inner = [at(y,z) for y,z in (
            (-3.426,.941),(-3.443,1.014),(-3.071,1.481),(-2.737,1.629),
            (-2.608,1.640),(-1.467,1.019),(-1.482,.941))]
        bezel = [p.lerp(mean(inner),.065) - side*.042 for p in inner]
        rear = [point(s*1.133,p.y,p.z) for p in inner]
        frame = [point(s*1.124,p.y,p.z) for p in outer]
        # A side wall with depth. The lower ledge is continuous, and the
        # cabin is behind the opening rather than visible all the way through.
        c = mean(inner)
        for i,p in enumerate(outer):
            j = (i+1)%len(outer)
            P = self.panels if i in (1,4) else self.recess
            P.sheet([p,outer[j],inner[j],inner[i]],(DOVE,CHALK,PEARL,PEARL,
                    PORCELAIN,PEARL,DOVE)[i],side)
            out = (outer[j]-p).cross(side)
            if out.dot(p-c)<0:
                out = -out
            self.recess.sheet([inner[i],inner[j],bezel[j],bezel[i]],STEEL,-out)
            self.recess.sheet([bezel[i],bezel[j],rear[j],rear[i]],
                              STEEL if i == 6 else BILGE,-out)
            self.recess.sheet([p,frame[i],frame[j],outer[j]],
                              PORCELAIN if i == 4 else DOVE,out)
        self.recess.sheet(rear,INK if self.far else BILGE,side)
        # Gusset seals the gap below the windscreen and turns its end under
        # the diagonal, terminating inside the shoulder rather than floating.
        a = point(s*1.372,-.451,.942)
        self.deckhouse.sheet([outer[5],outer[6],a-Z*.136,a],CHALK,Y+Z)
        self.deckhouse.sheet([outer[5],a,point(s*1.328,-1.083,.896)],PEARL,Z)
        self.recess.sheet([outer[0],outer[1],point(s*1.84,-4.799,.800),
                           point(s*1.89,-4.237,.732)],DOVE,side)
        self.recess.sheet([outer[1],point(s*1.84,-4.799,.800),
                           point(s*1.20,-4.799,.814),frame[1]],PEARL,-Y+Z)
        if self.far:
            return

        # Recessed bulkhead, inspection release and linked pipes.
        self.trim.box(point(s*1.165,-2.752,1.225),(.062,.716,.499),INTAKE)
        self.trim.beam(rear[0]+side*.081+Z*.046,rear[6]+side*.081+Z*.046,
                       .064,.043,STEEL)
        self.trim.beam(rear[0]+side*.067+Z*.129,rear[6]+side*.067+Z*.129,
                       .053,.044,INTAKE)
        self.trim.rod(point(s*1.295,-3.127,1.011),
                      point(s*1.295,-2.847,1.626),.057,STEEL,8)
        self.trim.beam(inner[4],inner[5],.034,.031,REVEAL,side)
        self.trim.beam(inner[0],inner[6],.033,.024,LIP,side)

        # The sloped heel catches fewer highlights. It is made of three
        # aperture-specific folded panels with shoulder breaks and a flush
        # black vent bed. The tab never projects aft of its supporting arch.
        p = outer[1].lerp(outer[2],.405)
        q = inner[1].lerp(inner[2],.511)
        self.trim.beam(p,q,.020,.012,REVEAL,side)
        self.trim.beam(outer[2],inner[2],.015,.014,REVEAL,side)
        self.trim.beam(outer[5],inner[5],.017,.012,REVEAL,side)
        self.trim.beam(outer[0],inner[0],.019,.013,REVEAL,side)
        blade = [at(-3.49,1.850),at(-2.856,1.900),at(-2.990,2.001),at(-3.355,2.012)]
        self.trim.relief(blade,side*.017,PEARL,REVEAL)
        vent = [at(y,z)+side*.017 for y,z in (
            (-3.394,1.894),(-3.008,1.917),(-3.054,1.976),(-3.358,1.979))]
        self.trim.relief(vent,side*.009,GAP,STEEL)
        if self.near:
            self.details.box(point(s*1.21,-2.776,1.241),(.045,.488,.276),GAP)
            self.details.box(point(s*1.239,-2.796,1.242),(.019,.415,.236),STEEL)
            self.details.box(point(s*1.260,-2.796,1.260),(.035,.359,.128),INTAKE)
            self.details.box(point(s*1.403,-3.246,1.075),(.342,.310,.227),INTAKE)
            self.details.box(point(s*1.452,-3.092,1.098),(.152,.022,.106),BILGE)
            self.details.rod(point(s*1.295,-3.026,1.236),
                             point(s*1.295,-2.988,1.317),.070,LIP)
            for i in range(3):
                x = s*(1.23+.078*i)
                a = point(x,-2.26,1.042)
                m = point(x,-2.205,1.334)
                self.details.rod(a,m,.024,RUBBER,6)
                self.details.rod(m,point(x,-2.35,1.468),.024,STEEL,6)
            for i in range(6):
                t = .13+i*.14
                self.details.beam(sample(vent,t,0)+side*.009,
                                  sample(vent,t,1)+side*.009,.018,.016,INTAKE,side)
            self.latch(at(-3.755,1.429),side)
            self.latch(at(-4.027,1.087),side)
            for y,z in ((-4.175,.991),(-3.505,1.696),(-2.671,1.775),
                        (-2.19,1.531),(-1.195,1.017),(-3.72,.897)):
                self.fastener(at(y,z),side,.017)
            # Narrow hinge crossing the rear door. The dark bar sits inside
            # a single cast shoe and the two pins clear the inner return.
            self.details.beam(at(-3.891,1.537),at(-3.588,1.575),.070,.038,STEEL,side)
            self.details.rod(at(-3.873,1.539)+side*.025,
                             at(-3.596,1.575)+side*.025,.015,INTAKE)
            self.weather([outer[6],outer[0],inner[0],inner[6]],side,s*41)
            self.weather([p,outer[2],inner[2],q],side,s*79)

    def helm(self, s: int) -> None:
        """Faceted side pane, wrapped gasket and dark interior instrument well."""
        side = X*s
        bottom = [point(0,.294,.989),point(s*.746,.105,.987),point(s*1.372,-.451,.942)]
        upper = [point(0,-1.724,2.018),point(s*.785,-1.903,2.026),
                 point(s*1.165,-2.204,2.002)]
        foot = point(s*1.328,-1.083,.896)
        heel = point(s*1.229,-2.987,1.987)
        for i in range(2):
            a, b = bottom[i:i+2]
            c, d = upper[i:i+2]
            self.panes.sheet([a,b,d,c],PANE,Y+Z)
            self.seals.beam(a,b,.067,.043,INK)
            self.seals.beam(c,d,.085,.092,INK)
        self.panes.sheet([bottom[-1],foot,heel,upper[-1]],PANE,side+Z*.2)
        self.seals.beam(foot,bottom[-1],.089,.080,EDGE)
        self.seals.beam(bottom[1],upper[1],.043,.034,EDGE)
        # A return between the root of the window and the outer cheek
        # prevents a narrow view of the sky through the front quarter.
        front = point(s*1.800,-.536,.950)
        crown = point(s*1.525,-3.076,2.069)
        self.deckhouse.sheet([front,foot,heel,crown],DOVE,Z+side)
        self.deckhouse.sheet([foot,heel,heel-X*(s*.169)-Z*.166,foot-X*(s*.184)],INK,-side)
        # A full black gasket closes the aft edge against the roof lip at
        # every angle. The cobalt strip remains a separate optical edge.
        self.seals.beam(heel,upper[2],.129,.124,RUBBER)
        self.seals.beam(bottom[2],upper[2],.083,.072,RUBBER)
        self.seals.beam(heel+side*.010,foot+side*.010,.081,.080,RUBBER)
        if self.far:
            return
        for i in (1,2):
            self.trim.beam(bottom[i]+Z*.027,upper[i]+Z*.017,.013,.019,COBALT)
            self.trim.beam(bottom[i-1]+Z*.020,bottom[i]+Z*.020,.015,.012,COBALT)
        self.trim.beam(heel+Z*.034,foot+Z*.026,.021,.018,COBALT)
        # Instrument nacelles hug the sloping glass. Their displays face the
        # occupant, so the exterior view catches detail instead of two billboards.
        self.seats.box(point(s*.552,-2.160,1.019),(.583,.66,.262),BILGE)
        self.seats.beam(point(s*.552,-2.38,1.11),point(s*.552,-2.564,1.61),
                        .547,.180,FABRIC, -Y)
        self.seats.box(point(s*.552,-2.57,1.637),(.322,.164,.165),INK)
        self.seats.box(point(s*.552,-1.122,1.041),(.655,.401,.327),INK)
        self.seats.slab(point(s*.552,-1.155,1.228),X*.307,
                        point(0,.105,.072),point(0,-.028,.040),EDGE)
        self.trim.slab(point(s*.552,-1.172,1.262),X*.25,
                       point(0,.074,.049),point(0,-.009,.013),SCREEN)
        if self.near:
            for off in (-.254,.254):
                self.seats.box(point(s*.552+off,-2.09,1.206),(.076,.417,.061),STEEL)
                self.seats.box(point(s*.552+off,-2.411,1.33),(.094,.164,.414),INK)
            self.details.rod(point(s*.312,-1.374,1.027),
                             point(s*.312,-1.558,1.251),.031,STEEL)
            self.details.box(point(s*.312,-1.551,1.249),(.071,.098,.093),RUBBER)
            self.details.box(point(s*.764,-1.354,1.145),(.061,.026,.031),TELLTALE)
            for i in range(5):
                self.details.box(point(s*(.32+.083*i),-1.332,1.155),
                                 (.044,.042,.037),LIP if i%2 else INK)

    def canopy(self) -> None:
        # The cabin is dark behind the cobalt sheet. Rear closure extends
        # up to the ceiling and down through the hull, including the far LOD.
        self.deckhouse.box(point(0,-2.971,1.357),(2.467,.242,1.218),BILGE)
        self.deckhouse.box(point(0,-1.817,.827),(2.603,2.489,.123),INK)
        self.deckhouse.sheet([point(-1.348,-.47,.934),point(-.751,.103,.998),
                              point(0,.297,.990),point(.751,.103,.998),
                              point(1.348,-.47,.934)],INK,Z)
        if not self.far:
            self.seals.beam(point(0,.290,.986),point(0,-1.723,2.015),.024,.021,INK)
            self.deckhouse.box(point(0,-2.773,1.367),(.524,.13,.855),INK)
            self.trim.box(point(0,-2.694,1.45),(.365,.049,.476),INTAKE)

        # The swept roof tip floats over the transom, with a real lower shell.
        slices = [(-4.207,1.328,1.969,2.017),(-3.406,1.508,1.809,2.218),
                  (-2.91,1.442,1.933,2.238),(-2.198,1.185,1.977,2.165),
                  (-1.90,.799,2.001,2.129),(-1.718,.058,1.996,2.068)]
        for s in (-1,1):
            def profile(v: tuple[float,float,float,float]) -> list[Vector]:
                y,w,b,t=v
                return [point(0,y,b),point(s*w,y,b),point(s*w,y,t-(t-b)*.326),
                        point(s*w*.66,y,t),point(0,y,t)]
            for i,(a,b) in enumerate(zip(slices,slices[1:])):
                lo, hi = profile(a),profile(b)
                self.deckhouse.sheet([lo[0],lo[1],hi[1],hi[0]],INTAKE,-Z)
                self.deckhouse.sheet([lo[1],lo[2],hi[2],hi[1]],PEARL,X*s)
                self.deckhouse.sheet([lo[2],lo[3],hi[3],hi[2]],PORCELAIN,Z)
                panel = self.panels if i in (1,2) else self.deckhouse
                panel.sheet([lo[3],lo[4],hi[4],hi[3]],CROWN,Z)
                if i == 0:
                    self.deckhouse.sheet(lo,CHALK,-Y)
                if i == len(slices)-2:
                    self.deckhouse.sheet(hi,CHALK,Y)

            # Rear shell slopes around the engine access and outboard rail.
            end = point(s*1.721,-4.435,.866)
            back = point(s*1.403,-3.463,1.885)
            knee = point(s*1.542,-3.074,2.018)
            self.rear_hatch(s,end,back)
            self.deckhouse.sheet([end,back,knee,point(s*1.227,-3.047,.836)],
                                 REVEAL,X*s)
            self.deckhouse.sheet([back,knee,point(0,knee.y,knee.z),
                                  point(0,back.y,back.z)],CHALK,Z)
            if self.far:
                continue
            self.folds.beam(point(s*.641,-3.676,2.167),
                            point(s*.511,-2.666,2.227),.113,.081,PEARL)
            self.trim.beam(point(s*.607,-3.587,2.175),
                           point(s*.543,-2.808,2.227),.033,.072,STEEL)
            self.folds.box(point(s*1.028,-3.051,2.154),(.291,.432,.091),DOVE)
            if self.near:
                self.details.box(point(s*1.028,-3.051,2.201),(.197,.344,.016),GAP)
                for i in range(7):
                    self.details.box(point(s*1.028,-3.195+.047*i,2.214),(.197,.016,.024),STEEL)
                for t in (0,1):
                    self.fastener(point(s*.797,-3.24+.256*t,2.228),Z,.020)
        if not self.far:
            self.folds.box(point(0,-3.169,2.219),(.808,.335,.080),PEARL)
            self.trim.box(point(0,-3.174,2.264),(.768,.241,.015),INTAKE)
            self.trim.box(point(0,-3.168,2.274),(.679,.178,.011),INK)

    def race(self) -> None:
        # Radius .575 plus .110 of recoil. All parts with r <= .685 remain
        # at or below the contact plane. Existing weapon sockets never move.
        n = self.race_sections
        c = BEARING
        self.trim.rod(c-Z*.365,c-Z*.075,.924,PEARL,n,.798)
        self.trim.rod(c-Z*.075,c-Z*.042,.798,STEEL,n,.765)
        self.trim.rod(c-Z*.042,c-Z*.015,.765,PORCELAIN,n,.735)
        self.trim.rod(c-Z*.015,c,.735,BILGE,n,.721)
        if self.far:
            return
        for i in range(16 if self.near else 8):
            theta = math.tau*i/(16 if self.near else 8)
            loc = c+point(math.sin(theta),math.cos(theta),0)*.766-Z*.059
            self.trim.rod(loc, loc+Z*.024, .023, LIP, 7 if self.near else 4)


def build(catalogue) -> None:
    """Author all LODs once. Existing scene objects remain untouched."""
    parts = ("Cutwater", "CutwaterGlass")
    names = [key for name in parts for key in catalogue.keys(name)]
    if any(bpy.data.collections.get(name) is not None for name in names):
        raise ValueError("Cutwater master collections already exist")
    library: dict[Finish,bpy.types.Material] = {}
    for i in range(max(map(catalogue.count, parts))):
        Vessel(i,library,catalogue).make()
