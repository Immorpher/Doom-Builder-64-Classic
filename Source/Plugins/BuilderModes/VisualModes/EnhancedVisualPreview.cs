// Render the authoring ENHANCED relationships directly. This file never
// writes map geometry, constructs BSP leaves or calls a node builder.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.VisualModes;

namespace CodeImp.DoomBuilder.BuilderModes
{
    internal sealed class EnhancedVisualPreview
    {
        private readonly Dictionary<Sector, List<EnhancedLink>> planes = new Dictionary<Sector, List<EnhancedLink>>();
        private readonly Dictionary<Linedef, List<EnhancedLink>> walls = new Dictionary<Linedef, List<EnhancedLink>>();
        private readonly HashSet<Sector> affected = new HashSet<Sector>();
        // Selection identity is independent of temporary render geometry.
        private struct TargetKey : IEquatable<TargetKey>
        {
            internal Sector HeightOwner;
            internal Sidedef Style;
            internal EnhancedTextureSlot Slot;
            internal int HeightMask;

            public bool Equals(TargetKey other)
            {
                return HeightOwner == other.HeightOwner && Style == other.Style &&
                    Slot == other.Slot && HeightMask == other.HeightMask;
            }

            public override bool Equals(object other)
            {
                return other is TargetKey && Equals((TargetKey)other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = HeightOwner == null ? 0 : HeightOwner.GetHashCode();
                    h = h * 397 ^ (Style == null ? 0 : Style.GetHashCode());
                    h = h * 397 ^ (int)Slot;
                    return h * 397 ^ HeightMask;
                }
            }
        }

        private readonly Dictionary<TargetKey, EnhancedEditTarget> targets =
            new Dictionary<TargetKey, EnhancedEditTarget>();

        internal EnhancedEditTarget Target(BaseVisualMode mode, Sector heightOwner, Sidedef side,
            EnhancedTextureSlot slot, int heightMask)
        {
            TargetKey key = new TargetKey { HeightOwner = heightOwner, Style = side, Slot = slot, HeightMask = heightMask };
            EnhancedEditTarget result;
            if(!targets.TryGetValue(key, out result))
            {
                result = new EnhancedEditTarget(mode, heightOwner, side, slot, heightMask);
                targets.Add(key, result);
            }
            return result;
        }

        internal void ClearSelection()
        {
            foreach(EnhancedEditTarget t in targets.Values) t.Selected = false;
        }

        private static readonly List<EnhancedLink> empty = new List<EnhancedLink>();

        internal bool HasLinks { get { return affected.Count != 0; } }
        internal bool Affects(Sector sector) { return affected.Contains(sector); }

        internal EnhancedVisualPreview()
        {
            // One identity resolution for the entire mode. No per-frame scan.
            foreach(EnhancedLink link in EnhancedSurfaceEditor.GetAllLinks())
            {
                if(link.Kind == EnhancedKind.Wall)
                {
                    Linedef line = link.Receptor as Linedef;
                    if(line == null || !(link.Donor is Linedef)) continue;
                    Add(walls, line, link);
                    if(line.Front != null) affected.Add(line.Front.Sector);
                    if(line.Back != null) affected.Add(line.Back.Sector);
                }
                else
                {
                    Sector sector = link.Receptor as Sector;
                    if(sector == null || !(link.Donor is Sector)) continue;
                    Add(planes, sector, link);
                    affected.Add(sector);
                    if(link.Kind == EnhancedKind.Volume)
                        foreach(Sidedef side in sector.Sidedefs)
                            if(side.Other != null) affected.Add(side.Other.Sector);
                }
            }
        }

        private static void Add<T>(Dictionary<T, List<EnhancedLink>> index, T element, EnhancedLink link)
        {
            List<EnhancedLink> links;
            if(!index.TryGetValue(element, out links))
            {
                links = new List<EnhancedLink>();
                index.Add(element, links);
            }
            links.Add(link);
        }

        private List<EnhancedLink> SectorLinks(Sector sector)
        {
            List<EnhancedLink> links;
            return sector != null && planes.TryGetValue(sector, out links) ? links : empty;
        }

        private bool HasFalsePlanes(Sector receptor)
        {
            foreach(EnhancedLink link in SectorLinks(receptor))
                if(link.Kind == EnhancedKind.Floor || link.Kind == EnhancedKind.Ceiling) return true;
            return false;
        }

        private bool HasVolume(Sector receptor, Sector donor)
        {
            foreach(EnhancedLink link in SectorLinks(receptor))
                if(link.Kind == EnhancedKind.Volume && link.Donor == donor) return true;
            return false;
        }

        private bool VolumeMaterial(Linedef line, Sector donor)
        {
            return (line.Front != null && HasVolume(line.Front.Sector, donor)) ||
                   (line.Back != null && HasVolume(line.Back.Sector, donor));
        }

        private static Sidedef Style(EnhancedLink link, Sidedef receiver)
        {
            Linedef donor = (Linedef)link.Donor;
            if(donor.IsDisposed) return null;
            Sidedef side = receiver.IsFront ? donor.Front : donor.Back;
            return side != null && !side.IsDisposed && side.Sector != null && !side.Sector.IsDisposed ? side : null;
        }

        internal static bool Visible(string texture)
        {
            return !string.IsNullOrEmpty(texture) && texture[0] != '-' &&
                !string.Equals(texture, "BLANK", StringComparison.OrdinalIgnoreCase);
        }

        private static string BandTexture(Sidedef style)
        {
            return Visible(style.LowTexture) ? style.LowTexture : style.MiddleTexture;
        }

        internal void AddGeometry(BaseVisualSector visual)
        {
            Sector room = visual.Sector;
            if(!Affects(room)) return;

            foreach(EnhancedLink link in SectorLinks(room))
            {
                Sector donor = (Sector)link.Donor;
                if(donor.IsDisposed) continue;
                int top = link.Kind == EnhancedKind.Floor ? donor.FloorHeight : donor.CeilHeight;
                int bottom = link.Kind == EnhancedKind.Volume ? donor.FloorHeight : top;
                int topHeight = link.Kind == EnhancedKind.Floor ? EnhancedEditTarget.FloorHeight : EnhancedEditTarget.CeilingHeight;
                int bottomHeight = link.Kind == EnhancedKind.Volume ? EnhancedEditTarget.FloorHeight : topHeight;
                AddPlane(visual, donor, donor.FloorTexture, top, false, topHeight);
                AddPlane(visual, donor, donor.CeilTexture, bottom, true, bottomHeight);
            }

            foreach(Sidedef side in room.Sidedefs)
            {
                List<EnhancedLink> links;
                if(!side.Line.EnhancedNoBsp && walls.TryGetValue(side.Line, out links)) AddWalls(visual, side, links);
            }
        }

        private static void AddPlane(BaseVisualSector visual, Sector donor, string texture, int z, bool ceiling, int heightMask)
        {
            if(!Visible(texture) || General.Map.IsSkyFlat(texture)) return;
            // The compiler retains the liquid flag only on the donated top
            // face. Its opaque layer is the next flat in the game texture list.
            string liquidBase = !ceiling && TextureScroll.IsLiquid(donor) ? TextureScroll.GetLiquidBaseName(donor) : null;
            if(liquidBase != null)
                visual.AddGeometry(new EnhancedPreviewGeometry(visual, donor, liquidBase, z, false, 1, heightMask));
            visual.AddGeometry(new EnhancedPreviewGeometry(visual, donor, texture, z, ceiling, liquidBase != null ? 2 : 0, heightMask));
        }

        // The compiler prefers the actual volume cap's sector, then a legacy
        // companion sector with matching heights. A blank matched side is an
        // intentional invisible face. Front/back material orientation is never
        // inferred from the position of the detached control outline.
        private Sidedef VolumeStyle(Sidedef receiver, List<EnhancedLink> links, Sector donor, HashSet<EnhancedLink> used)
        {
            for(int pass = 0; pass < 2; pass++)
            {
                Sidedef chosen = null;
                bool matched = false;
                for(int i = links.Count - 1; i >= 0; i--)
                {
                    EnhancedLink link = links[i];
                    Sidedef style = Style(link, receiver);
                    if(style == null) continue;
                    Sector source = style.Sector;
                    if(pass == 0)
                    {
                        if(source != donor) continue;
                    }
                    else
                    {
                        if(used.Contains(link) || VolumeMaterial(receiver.Line, source) ||
                           source.FloorHeight != donor.FloorHeight || source.CeilHeight != donor.CeilHeight) continue;
                    }

                    if(donor.FloorHeight >= donor.CeilHeight || !Visible(BandTexture(style)))
                    {
                        used.Add(link);
                        matched = true;
                        continue;
                    }
                    matched = true;
                    if(chosen == null)
                    {
                        chosen = style;
                        used.Add(link);
                    }
                }
                if(matched) return chosen;
            }
            return null;
        }

        private void AddVolumeWalls(BaseVisualSector visual, Sidedef receiver, List<EnhancedLink> links,
            Sector inside, Sector outside, HashSet<EnhancedLink> used)
        {
            foreach(EnhancedLink link in SectorLinks(inside))
            {
                if(link.Kind != EnhancedKind.Volume) continue;
                Sector donor = (Sector)link.Donor;
                if(donor.IsDisposed || HasVolume(outside, donor)) continue;
                Sidedef style = VolumeStyle(receiver, links, donor, used);
                if(style != null)
                    AddWall(visual, receiver, style, BandTexture(style), donor.FloorHeight, donor.CeilHeight,
                        donor.CeilHeight, donor, BandSlot(style));
            }
        }

        private void AddWalls(BaseVisualSector visual, Sidedef receiver, List<EnhancedLink> links)
        {
            Sector room = receiver.Sector;
            Sector other = receiver.Other != null ? receiver.Other.Sector : null;
            HashSet<EnhancedLink> used = new HashSet<EnhancedLink>();

            // Both sides of a volume boundary may own faces. A void boundary
            // has no exterior face; the normal physical wall remains intact.
            if(other != null)
            {
                // Match the compiler's order (front volume, then back).
                Sector front = receiver.IsFront ? room : other;
                Sector back = receiver.IsFront ? other : room;
                AddVolumeWalls(visual, receiver, links, front, back, used);
                AddVolumeWalls(visual, receiver, links, back, front, used);
            }

            // Legacy upper/lower donations on false-plane steps can supply
            // the corresponding physical wall material. New middle-only
            // donations never replace an entire physical span this way.
            if(other != null && HasFalsePlanes(room))
            {
                AddLegacySpan(visual, receiver, links, used, room.FloorHeight, other.FloorHeight, false);
                AddLegacySpan(visual, receiver, links, used, other.CeilHeight, room.CeilHeight, true);
            }

            // Anything not consumed by a volume or old step style is a
            // standalone wall band. Clip to THIS side's physical room.
            for(int i = links.Count - 1; i >= 0; i--)
            {
                EnhancedLink link = links[i];
                Sidedef style = Style(link, receiver);
                if(style == null || used.Contains(link) || VolumeMaterial(receiver.Line, style.Sector)) continue;
                AddWall(visual, receiver, style, BandTexture(style), style.Sector.FloorHeight,
                    style.Sector.CeilHeight, style.Sector.CeilHeight, style.Sector, BandSlot(style),
                    BandSlot(style) == EnhancedTextureSlot.Middle);
            }
        }

        private void AddLegacySpan(BaseVisualSector visual, Sidedef receiver, List<EnhancedLink> links,
            HashSet<EnhancedLink> used, int lo, int hi, bool upper)
        {
            if(hi <= lo) return;
            for(int i = links.Count - 1; i >= 0; i--)
            {
                EnhancedLink link = links[i];
                Sidedef style = Style(link, receiver);
                if(style == null || VolumeMaterial(receiver.Line, style.Sector) ||
                    (!Visible(style.LowTexture) && !Visible(style.HighTexture)) ||
                    style.Sector.FloorHeight > lo || style.Sector.CeilHeight < hi) continue;
                string texture = upper ? style.HighTexture : style.LowTexture;
                used.Add(link);
                AddWall(visual, receiver, style, texture, lo, hi, hi, null,
                    upper ? EnhancedTextureSlot.Upper : EnhancedTextureSlot.Lower);
                return;
            }
        }

        private static EnhancedTextureSlot BandSlot(Sidedef style)
        {
            return Visible(style.LowTexture) ? EnhancedTextureSlot.Lower : EnhancedTextureSlot.Middle;
        }

        private static void AddWall(BaseVisualSector visual, Sidedef receiver, Sidedef style,
            string texture, int lo, int hi, int anchor, Sector heightOwner, EnhancedTextureSlot slot,
            bool nativeMiddleBand = false)
        {
            // Native middle-band leaves retain their entire authored range,
            // including portions outside the receptor's physical opening.
            // The actual visible flats/walls occlude them, not a Z clamp.
            bool bottomVisible = nativeMiddleBand || lo >= receiver.Sector.FloorHeight;
            bool topVisible = nativeMiddleBand || hi <= receiver.Sector.CeilHeight;
            if(!nativeMiddleBand)
            {
                lo = Math.Max(lo, receiver.Sector.FloorHeight);
                hi = Math.Min(hi, receiver.Sector.CeilHeight);
            }
            if(hi <= lo || !Visible(texture) || receiver.Line.Length <= 0.001f) return;
            visual.AddGeometry(new EnhancedPreviewGeometry(visual, receiver, style, texture, lo, hi, anchor,
                heightOwner, slot, bottomVisible, topVisible, nativeMiddleBand));
        }
    }

    // Render geometry owns transient vertices; edit targets own persistent selection.
    internal sealed class EnhancedPreviewGeometry : VisualGeometry, ILiquidLayer
    {
        // A very small device-depth offset for coincident native surfaces.
        // Unlike moving a wall inward it cannot leave a gap along its edges.
        private const float COPLANAR_BIAS = -0.0000002f;
        private readonly Sector donor;
        private readonly Sidedef style;
        private readonly string name;
        private readonly float low, high, anchor, authoredBottom;
        private readonly bool ceiling, legacyUpper, legacyWall, middleWall, nativeMiddleBand;
        private readonly int layer;
        private bool waiting;
        private readonly float bias;
        private readonly EnhancedEditTarget body, bottomEdge, topEdge;

        internal EnhancedEditTarget EditTarget
        {
            get
            {
                if(bottomEdge == null && topEdge == null) return body;
                // Inner hit zones prevent a thin band from becoming all edge.
                float distance = (pickintersect - General.Map.VisualCamera.Position).GetLength();
                float tolerance = Math.Min((high - low) * 0.25f, Math.Max(4f, Math.Min(16f, distance * 0.015f)));
                if(bottomEdge != null && pickintersect.z - low <= tolerance) return bottomEdge;
                if(topEdge != null && high - pickintersect.z <= tolerance) return topEdge;
                return body;
            }
        }

        internal void UpdateSelection()
        {
            Selected = body != null && body.Selected;
        }

        public override bool HighlightFace { get { return EditTarget == body; } }

        public override void AppendEditWireframe(List<WorldVertex> lines, bool highlighted, bool showSelection)
        {
            if(bottomEdge != null) AppendEdge(lines, bottomEdge, low, highlighted, showSelection);
            if(topEdge != null) AppendEdge(lines, topEdge, high, highlighted, showSelection);
        }

        private void AppendEdge(List<WorldVertex> lines, EnhancedEditTarget edge, float z,
            bool highlighted, bool showSelection)
        {
            bool hover = highlighted && EditTarget == edge;
            if(!hover && !(showSelection && edge.Selected)) return;
            PixelColor color = hover ? General.Colors.Highlight3D : General.Colors.Selection3D;
            color.a = 255;
            Vector2D a = Sidedef.Line.Start.Position;
            Vector2D b = Sidedef.Line.End.Position;
            lines.Add(new WorldVertex(a.x, a.y, z, color.ToInt(), 0f, 0f));
            lines.Add(new WorldVertex(b.x, b.y, z, color.ToInt(), 0f, 0f));
        }

        internal Sidedef DonorSide { get { return style; } }
        public int LiquidLayer { get { return layer; } }
        public override Sector ScrollSector { get { return donor; } }
        // Preview the authored donor's local light thinker, with no bake.
        public override Sector GlowSector
        {
            get { return !legacyWall && EnhancedSurfaceEditor.IsSurfaceLightEffect(donor.Effect) ? donor : null; }
        }
        public override ScrollSurface ScrollKind
        {
            get { return style != null ? ScrollSurface.Wall : (ceiling ? ScrollSurface.Ceiling : ScrollSurface.Floor); }
        }
        // Each baked donated wall is a front-facing render line, even when
        // the source style comes from the back sidedef of its control line.
        public override Linedef ScrollWallLine { get { return style != null ? style.Line : null; } }
        // Both mirror axes are material flags, taken from the donor rather
        // than the physical receptor. The ordinary renderer handles sampling.
        public override Linedef TextureFlagsLine { get { return style != null ? style.Line : null; } }
        public override float RenderDepthBias { get { return bias; } }

        internal EnhancedPreviewGeometry(BaseVisualSector visual, Sector donor, string texture,
            int z, bool ceiling, int liquidLayer, int heightMask) : base(visual)
        {
            this.donor = donor;
            this.name = texture;
            this.low = this.high = z;
            this.ceiling = ceiling;
            this.layer = liquidLayer;
            if(layer != 1)
                body = visual.Mode.EnhancedPreview.Target(visual.Mode, donor, null,
                    ceiling ? EnhancedTextureSlot.Ceiling : EnhancedTextureSlot.Floor, heightMask);
            UpdateSelection();
            bias = z == visual.Sector.FloorHeight || z == visual.Sector.CeilHeight ? COPLANAR_BIAS : 0.0f;
            Setup();
        }

        internal EnhancedPreviewGeometry(BaseVisualSector visual, Sidedef receiver, Sidedef style,
            string texture, int lo, int hi, int anchor, Sector heightOwner, EnhancedTextureSlot slot,
            bool bottomVisible, bool topVisible, bool nativeMiddleBand) : base(visual, receiver)
        {
            this.donor = style.Sector;
            this.style = style;
            this.name = texture;
            this.low = lo;
            this.high = hi;
            this.anchor = anchor;
            authoredBottom = heightOwner != null ? heightOwner.FloorHeight : lo;
            middleWall = slot == EnhancedTextureSlot.Middle;
            this.nativeMiddleBand = nativeMiddleBand;
            legacyWall = heightOwner == null;
            legacyUpper = legacyWall && slot == EnhancedTextureSlot.Upper;
            body = visual.Mode.EnhancedPreview.Target(visual.Mode, heightOwner, style, slot,
                heightOwner != null ? EnhancedEditTarget.FloorHeight | EnhancedEditTarget.CeilingHeight : 0);
            // A clipped physical boundary is not an authored band edge.
            if(heightOwner != null && bottomVisible)
                bottomEdge = visual.Mode.EnhancedPreview.Target(visual.Mode, heightOwner, style, slot, EnhancedEditTarget.FloorHeight);
            if(heightOwner != null && topVisible)
                topEdge = visual.Mode.EnhancedPreview.Target(visual.Mode, heightOwner, style, slot, EnhancedEditTarget.CeilingHeight);
            UpdateSelection();
            bias = COPLANAR_BIAS;
            Setup();
        }

        // Hit testing: an opaque preview must not let a mapper
        // accidentally edit the ordinary surface behind it. The base liquid
        // layer is skipped so only the visible top represents that surface.
        public override bool PickFastReject(Vector3D from, Vector3D to, Vector3D dir)
        {
            if(style != null) return pickintersect.z >= low && pickintersect.z <= high;
            if(layer == 1) return false;
            if(ceiling ? (from.z >= high || to.z <= high) : (from.z <= high || to.z >= high))
                return false;
            pickrayu = (high - from.z) / (to.z - from.z);
            pickintersect = from + (to - from) * pickrayu;
            return true;
        }

        public override bool PickAccurate(Vector3D from, Vector3D to, Vector3D dir, ref float u_ray)
        {
            if(style == null && !Sector.Sector.Intersect(new Vector2D(pickintersect.x, pickintersect.y))) return false;
            // Prefer a donated material at an exactly coincident physical wall.
            u_ray = bias != 0f ? Math.Max(pickrayu * 0.999999f, 0.000000001f) : pickrayu;
            return true;
        }

        // Image dimensions and alpha classification are only final when the
        // background resource loader finishes. Rebuild these vertices then.
        internal void ProcessTexture()
        {
            if(waiting && Texture != null && Texture.IsImageLoaded) Setup();
        }

        private void Setup()
        {
            Texture = (style == null ? General.Map.Data.GetFlatImage(name) :
                General.Map.Data.GetTextureImage(name)) ?? General.Map.Data.MissingTexture3D;
            waiting = !Texture.IsImageLoaded;
            RenderPass = RenderPass.Solid;
            if(layer == 2) RenderPass = RenderPass.Alpha;
            else if(layer != 1 && Texture.IsImageLoaded && Texture.HasTransparency)
                RenderPass = Texture.IsTranslucent ? RenderPass.Alpha : RenderPass.Mask;

            if(style == null) BuildPlane();
            else BuildWall();
        }

        private void BuildPlane()
        {
            Sector room = Sector.Sector;
            if(room.Triangles == null)
            {
                SetVertices(new WorldVertex[0]);
                return;
            }
            IList<Vector2D> points = room.Triangles.Vertices;
            int color = ceiling ? donor.CeilColor.GetColor() : donor.FloorColor.GetColor();
            if(layer == 2) color = (160 << 24) | (color & 0x00ffffff);
            WorldVertex[] vertices = new WorldVertex[points.Count];
            for(int i = 0; i < vertices.Length; i++)
            {
                Vector2D p = points[i];
                vertices[i] = new WorldVertex(p.x, p.y, high, color, p.x / 64f, -p.y / 64f);
            }
            if(ceiling)
                for(int i = 0; i + 2 < vertices.Length; i += 3)
                {
                    WorldVertex v = vertices[i];
                    vertices[i] = vertices[i + 1];
                    vertices[i + 1] = v;
                }
            SetVertices(vertices);
        }

        private static int MixLight(int bottom, int top, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            PixelColor a = PixelColor.FromInt(bottom), b = PixelColor.FromInt(top);
            return new PixelColor(255, (byte)(a.r + (b.r - a.r) * t),
                (byte)(a.g + (b.g - a.g) * t), (byte)(a.b + (b.b - a.b) * t)).ToInt();
        }

        private void BuildWall()
        {
            Sidedef receiver = Sidedef;
            Vector2D a = receiver.IsFront ? receiver.Line.Start.Position : receiver.Line.End.Position;
            Vector2D b = receiver.IsFront ? receiver.Line.End.Position : receiver.Line.Start.Position;
            float w = Math.Max(1f, Texture.ScaledWidth);
            float h = Math.Max(1f, Texture.ScaledHeight);
            float ox = style.OffsetX, oy = style.OffsetY;
            if(General.Map.Config.ScaledTextureOffsets && !Texture.WorldPanning)
            {
                ox *= Texture.Scale.x;
                oy *= Texture.Scale.y;
            }
            float u0 = ox / w, u1 = (ox + receiver.Line.Length) / w;
            Linedef line = style.Line;
            // Middle-slot donors follow their original, unclipped height
            // range. Legacy lower/upper slots keep native step pegging.
            float peg = anchor;
            if(middleWall)
            {
                if(line.IsFlagSet(General.Map.Config.LowerUnpeggedFlag))
                    peg = authoredBottom;
                else if(line.IsFlagSet(General.Map.Config.UpperUnpeggedFlag))
                    peg = 0f;
            }
            else if(legacyUpper)
            {
                // A true upper slot uses the same native texture alignment
                // (including the mirrored bottom-pegged case) as VisualUpper.
                if(!line.IsFlagSet(General.Map.Config.UpperUnpeggedFlag))
                    peg = low + h * (line.IsFlagSet("2147483648") ? 2f : 1f);
            }
            else if(line.IsFlagSet(General.Map.Config.LowerUnpeggedFlag))
                peg = receiver.Sector.CeilHeight;
            float v0 = (oy + peg - high) / h, v1 = (oy + peg - low) / h;

            // A standalone native middle wall interpolates between the
            // authored donor edges, even where the room clips its geometry.
            // Volume sides and legacy lower-slot bands still use the
            // synthetic lower-wall color range and Peg Lower Wall Color.
            // Preserve the donor-light preview for legacy step donations.
            Sector light = donor;
            int top, bottom;
            if(!line.IsFlagSet("8388608"))
                top = bottom = light.ThingColor.GetColor();
            else
            {
                top = light.TopColor.GetColor();
                bottom = light.LowerColor.GetColor();
                float floor = low;
                float ceil = receiver.Sector.CeilHeight;
                if(nativeMiddleBand && anchor > authoredBottom)
                {
                    int fullTop = top;
                    top = MixLight(bottom, fullTop, (high - authoredBottom) / (anchor - authoredBottom));
                    bottom = MixLight(bottom, fullTop, (low - authoredBottom) / (anchor - authoredBottom));
                }
                else if(!nativeMiddleBand && !legacyWall && ceil > floor && !line.IsFlagSet("4194304"))
                {
                    int fullTop = top;
                    top = MixLight(bottom, fullTop, (high - floor) / (ceil - floor));
                    bottom = MixLight(bottom, fullTop, (low - floor) / (ceil - floor));
                }
            }
            WorldVertex[] v = new WorldVertex[6];
            v[0] = new WorldVertex(a.x, a.y, low, bottom, u0, v1);
            v[1] = new WorldVertex(a.x, a.y, high, top, u0, v0);
            v[2] = new WorldVertex(b.x, b.y, high, top, u1, v0);
            v[3] = v[0];
            v[4] = v[2];
            v[5] = new WorldVertex(b.x, b.y, low, bottom, u1, v1);
            SetVertices(v);
        }
    }

    internal enum EnhancedTextureSlot { Floor, Ceiling, Lower, Middle, Upper }

    // One receiver per authoring source/face/edge. Never edits the receptor or
    // stores an index into the BSP output. Rebuilding previews reuses these
    // receivers so selecting both band edges survives repeated wheel actions.
    internal sealed class EnhancedEditTarget : IVisualEventReceiver
    {
        internal const int FloorHeight = 1, CeilingHeight = 2, Offset = 4;
        private const int FloorLight = 8, CeilingLight = 16, WallLight = 32;
        private readonly BaseVisualMode mode;
        private readonly Sector heightOwner;
        private readonly Sidedef style;
        private readonly EnhancedTextureSlot slot;
        private readonly int heightMask;
        internal bool Selected { get; set; }
        internal bool IsWall { get { return style != null; } }
        internal Sector MaterialSector { get { return IsWall ? style.Sector : heightOwner; } }
        internal Sidedef Style { get { return style; } }

        internal EnhancedEditTarget(BaseVisualMode mode, Sector heightOwner, Sidedef style,
            EnhancedTextureSlot slot, int heightMask)
        {
            this.mode = mode;
            this.heightOwner = heightOwner;
            this.style = style;
            this.slot = slot;
            this.heightMask = heightMask;
        }

        public void OnSelectBegin() { mode.LockTarget(); }
        public void OnSelectEnd()
        {
            mode.UnlockTarget();
            Selected = !Selected;
            if(Selected) mode.AddSelectedObject(this);
            else mode.RemoveSelectedObject(this);
        }

        private static int ClampShort(int n)
        {
            return Math.Max(short.MinValue, Math.Min(short.MaxValue, n));
        }

        public void OnChangeTargetHeight(int amount)
        {
            if(heightOwner == null || heightOwner.IsDisposed || heightMask == 0)
            {
                mode.SetActionResult("This donated wall uses the physical step height.");
                return;
            }
            int mask = mode.ClaimEnhancedEdit(heightOwner, heightMask);
            int floor = heightOwner.FloorHeight, ceil = heightOwner.CeilHeight;
            if((mask & FloorHeight) != 0) floor = ClampShort(floor + amount);
            if((mask & CeilingHeight) != 0) ceil = ClampShort(ceil + amount);
            if(floor == heightOwner.FloorHeight && ceil == heightOwner.CeilHeight) return;
            // Do not clamp a height against the opposite cap: inverted and
            // zero-thickness volumes are deliberately legal authoring data.
            mode.CreateUndo("Change enhanced height");
            if(floor != heightOwner.FloorHeight) heightOwner.FloorHeight = floor;
            if(ceil != heightOwner.CeilHeight) heightOwner.CeilHeight = ceil;
            mode.EnhancedSourceChanged(heightOwner, false);
            mode.SetActionResult("Enhanced donor heights: " + floor + ", " + ceil + ".");
        }

        private void SetOffsets(int x, int y)
        {
            if(!IsWall || style.IsDisposed || mode.ClaimEnhancedEdit(style, Offset) == 0) return;
            x = ClampShort(x);
            y = ClampShort(y);
            if(x == style.OffsetX && y == style.OffsetY) return;
            mode.CreateUndo("Change enhanced texture offsets");
            style.OffsetX = x;
            style.OffsetY = y;
            mode.EnhancedSourceChanged(style.Sector, false);
            mode.SetActionResult("Changed donor texture offsets to " + x + ", " + y + ".");
        }

        public void OnChangeTextureOffset(int horizontal, int vertical)
        {
            if(IsWall) SetOffsets(style.OffsetX - horizontal, style.OffsetY - vertical);
        }
        public void OnResetTextureOffset() { SetOffsets(0, 0); }
        public void OnCopyTextureOffsets()
        {
            if(!IsWall) return;
            BuilderPlug.Me.CopiedOffsets = new Point(style.OffsetX, style.OffsetY);
            mode.SetActionResult("Copied donor texture offsets.");
        }
        public void OnPasteTextureOffsets()
        {
            SetOffsets(BuilderPlug.Me.CopiedOffsets.X, BuilderPlug.Me.CopiedOffsets.Y);
        }

        public string GetTextureName()
        {
            switch(slot)
            {
                case EnhancedTextureSlot.Floor: return MaterialSector.FloorTexture;
                case EnhancedTextureSlot.Ceiling: return MaterialSector.CeilTexture;
                case EnhancedTextureSlot.Lower: return style.LowTexture;
                case EnhancedTextureSlot.Upper: return style.HighTexture;
                default: return style.MiddleTexture;
            }
        }

        public void ApplyTexture(string texture)
        {
            if(string.IsNullOrEmpty(texture) || texture == GetTextureName()) return;
            mode.CreateUndo("Change enhanced texture " + texture);
            switch(slot)
            {
                case EnhancedTextureSlot.Floor: MaterialSector.SetFloorTexture(texture); break;
                case EnhancedTextureSlot.Ceiling: MaterialSector.SetCeilTexture(texture); break;
                case EnhancedTextureSlot.Lower: style.SetTextureLow(texture); break;
                case EnhancedTextureSlot.Upper: style.SetTextureHigh(texture); break;
                default: style.SetTextureMid(texture); break;
            }
            mode.EnhancedSourceChanged(MaterialSector, true);
        }

        public void OnSelectTexture()
        {
            if(!General.Interface.IsActiveWindow) return;
            string old = GetTextureName();
            string texture = IsWall ? General.Interface.BrowseTexture(General.Interface, old) :
                General.Interface.BrowseFlat(General.Interface, old);
            if(!string.IsNullOrEmpty(texture) && texture != old) mode.ApplySelectTexture(texture, !IsWall);
        }
        public void OnCopyTexture()
        {
            string texture = GetTextureName();
            if(!IsWall || General.Map.Config.MixTexturesFlats) BuilderPlug.Me.CopiedFlat = texture;
            if(IsWall || General.Map.Config.MixTexturesFlats) BuilderPlug.Me.CopiedTexture = texture;
            mode.SetActionResult("Copied enhanced texture " + texture + ".");
        }
        public void OnPasteTexture()
        {
            ApplyTexture(IsWall ? BuilderPlug.Me.CopiedTexture : BuilderPlug.Me.CopiedFlat);
        }

        public void OnCopyLight()
        {
            Sector s = MaterialSector;
            BuilderPlug.Me.CopiedLights = new Lights[] { s.CeilColor, s.FloorColor, s.ThingColor, s.TopColor, s.LowerColor };
            mode.SetActionResult("Copied donor sector lights.");
        }
        public void OnPasteLight()
        {
            Lights[] lights = BuilderPlug.Me.CopiedLights;
            if(lights == null) return;
            Sector s = MaterialSector;
            int mask = IsWall ? WallLight : slot == EnhancedTextureSlot.Floor ? FloorLight : CeilingLight;
            if(mode.ClaimEnhancedEdit(s, mask) == 0) return;
            mode.CreateUndo("Paste enhanced surface light");
            if(IsWall) { s.TopColor = lights[3]; s.LowerColor = lights[4]; }
            else if(slot == EnhancedTextureSlot.Floor) s.FloorColor = lights[1];
            else s.CeilColor = lights[0];
            mode.EnhancedSourceChanged(s, false);
            mode.SetActionResult("Pasted enhanced surface light.");
        }

        public void OnEditBegin() { mode.LockTarget(); }
        public void OnEditEnd()
        {
            if(!General.Interface.IsActiveWindow) return;
            List<IVisualEventReceiver> selection = mode.GetSelectedObjects(!IsWall, IsWall, false);
            if(IsWall)
            {
                List<Linedef> lines = new List<Linedef>();
                foreach(IVisualEventReceiver obj in selection)
                {
                    EnhancedEditTarget t = obj as EnhancedEditTarget;
                    if(t != null && t.IsWall && !lines.Contains(t.style.Line)) lines.Add(t.style.Line);
                }
                if(lines.Count == 0) lines.Add(style.Line);
                if(General.Interface.ShowEditLinedefs(lines) == DialogResult.OK)
                    foreach(Linedef line in lines)
                    {
                        if(line.Front != null) mode.EnhancedSourceChanged(line.Front.Sector, true);
                        if(line.Back != null) mode.EnhancedSourceChanged(line.Back.Sector, true);
                    }
            }
            else
            {
                List<Sector> sectors = new List<Sector>();
                foreach(IVisualEventReceiver obj in selection)
                {
                    EnhancedEditTarget t = obj as EnhancedEditTarget;
                    if(t != null && !t.IsWall && !sectors.Contains(t.MaterialSector)) sectors.Add(t.MaterialSector);
                }
                if(sectors.Count == 0) sectors.Add(MaterialSector);
                if(General.Interface.ShowEditSectors(sectors) == DialogResult.OK)
                    foreach(Sector s in sectors) mode.EnhancedSourceChanged(s, true);
            }
        }

        // These operations depend on physical adjacency or topology, or on
        // properties which are not represented by an ENHANCED visual face.
        // They must never fall through to the receptor geometry.
        public void OnMouseMove(MouseEventArgs e) { }
        public void OnChangeTargetBrightness(bool up) { }
        public void OnCopyProperties() { }
        public void OnPasteProperties() { }
        public void OnTextureAlign(bool alignx, bool aligny) { }
        public void OnTextureFloodfill() { }
        public void OnToggleUpperUnpegged()
        {
            if(IsWall) mode.ApplyUpperUnpegged(!style.Line.IsFlagSet(General.Map.Config.UpperUnpeggedFlag));
        }
        public void OnToggleLowerUnpegged()
        {
            if(IsWall) mode.ApplyLowerUnpegged(!style.Line.IsFlagSet(General.Map.Config.LowerUnpeggedFlag));
        }
        public void ApplyUpperUnpegged(bool set)
        {
            ApplyPeg(General.Map.Config.UpperUnpeggedFlag, set, "upper");
        }
        public void ApplyLowerUnpegged(bool set)
        {
            ApplyPeg(General.Map.Config.LowerUnpeggedFlag, set, "lower");
        }
        private void ApplyPeg(string flag, bool set, string name)
        {
            if(!IsWall || style.IsDisposed || style.Line.IsDisposed || style.Line.IsFlagSet(flag) == set) return;
            mode.CreateUndo("Change enhanced " + name + "-unpegged setting");
            style.Line.SetFlag(flag, set);
            // The linedef material is shared by its front and back as well
            // as every receptor which uses it. Rebuild all dependent previews.
            mode.EnhancedSourceChanged(style.Sector, false);
            if(style.Other != null && style.Other.Sector != style.Sector)
                mode.EnhancedSourceChanged(style.Other.Sector, false);
            mode.SetActionResult((set ? "Set" : "Removed") + " donor " + name + "-unpegged setting.");
        }
        public void OnProcess(double deltatime) { }
        public void OnInsert() { }
        public void OnDelete() { }
    }
}
