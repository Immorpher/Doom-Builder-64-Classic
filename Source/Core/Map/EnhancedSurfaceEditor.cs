// Creation of ordinary authoring geometry and direct ENHANCED FS2 links.
// No generated BSP geometry is edited here.
using System;
using System.Collections.Generic;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.IO;

namespace CodeImp.DoomBuilder.Map
{
    public sealed class EnhancedLink
    {
        public readonly MapElement Receptor, Donor;
        public readonly EnhancedKind Kind;
        internal readonly EnhancedReference Reference;
        internal EnhancedLink(MapElement receptor, MapElement donor, EnhancedReference reference)
        {
            Receptor = receptor; Donor = donor; Kind = reference.Kind; Reference = reference;
        }
        public override string ToString()
        {
            string type = Kind == EnhancedKind.Wall ? "Linedef" : "Sector";
            string role = Kind == EnhancedKind.Volume ? "Floating sector" :
                Kind == EnhancedKind.Wall ? "Wall surface" : "False surface (" + Kind.ToString().ToLowerInvariant() + ")";
            return type + " " + Receptor.Index + "  ->  " + type + " " + Donor.Index + "   " + role;
        }
    }

    public static class EnhancedSurfaceEditor
    {
        private const int Size = 32;
        private const int MaxSurfaces = 8;
        public static bool Active
        {
            get { return General.Map != null && General.Map.FormatInterface is Doom64EnhancedMapSetIO; }
        }

        // Resolve stable editor identities, not indices or gameplay tags.
        // During StitchGeometry, BeginAddRemove deliberately forbids
        // enumerating the geometry collections. Their active Count and
        // indexed MapSet getters remain valid. Resolve both passes before
        // making any further geometry changes, without unlocking the map.
        private static List<EnhancedLink> Resolve<T>(int count, Func<int, T> getElement) where T : MapElement
        {
            Dictionary<string, T> donors = new Dictionary<string, T>();
            List<EnhancedLink> result = new List<EnhancedLink>();
            for(int i = 0; i < count; i++)
            {
                T element = getElement(i);
                if(element != null && !element.IsDisposed && element.EnhancedIdentity.Length != 0)
                    donors[element.EnhancedIdentity] = element;
            }
            for(int i = 0; i < count; i++)
            {
                T element = getElement(i);
                if(element != null && !element.IsDisposed)
                    foreach(EnhancedReference reference in element.EnhancedReferences)
                    {
                        T donor;
                        if(donors.TryGetValue(reference.Donor, out donor))
                            result.Add(new EnhancedLink(element, donor, reference));
                    }
            }
            return result;
        }

        private static List<EnhancedLink> ResolveSectors(MapSet map)
        {
            return Resolve<Sector>(map.Sectors.Count, map.GetSectorByIndex);
        }

        private static List<EnhancedLink> ResolveLinedefs(MapSet map)
        {
            return Resolve<Linedef>(map.Linedefs.Count, map.GetLinedefByIndex);
        }

        public static List<EnhancedLink> GetLinks(MapElement element)
        {
            List<EnhancedLink> result = new List<EnhancedLink>();
            if(!Active || element == null || element.IsDisposed) return result;
            List<EnhancedLink> links = element is Sector ? ResolveSectors(General.Map.Map) :
                ResolveLinedefs(General.Map.Map);
            foreach(EnhancedLink link in links)
                if(link.Receptor == element || link.Donor == element) result.Add(link);
            return result;
        }
        // Called by Linedef.Split, not a specific editing mode. The two
        // physical child lines have their original direction and sidedefs.
        // Split dedicated donor controls with the same relative parameter,
        // but advance texture offsets in RECEPTOR units, not control units.
        internal static bool PropagateLinedefSplit(Linedef first, Linedef second)
        {
            if(!Active || first.Map != General.Map.Map || !first.HasEnhancedReferences)
                return true;

            List<EnhancedLink> links = ResolveLinedefs(first.Map);
            Vector2D axis = second.End.Position - first.Start.Position;
            Vector2D displacement = first.End.Position - first.Start.Position;
            double lengthSquared = (double)axis.x * axis.x + (double)axis.y * axis.y;
            double t = lengthSquared > 0 ?
                ((double)axis.x * displacement.x + (double)axis.y * displacement.y) / lengthSquared : 0.5;
            if(double.IsNaN(t) || double.IsInfinity(t)) t = 0.5;
            int firstLength = (int)Vector2D.Distance(first.Start.Position, first.End.Position);
            int secondLength = (int)Vector2D.Distance(second.Start.Position, second.End.Position);

            foreach(EnhancedLink link in links)
            {
                if(link.Receptor != first || link.Kind != EnhancedKind.Wall) continue;
                Linedef donor = (Linedef)link.Donor;
                bool shared = donor.HasEnhancedReferences;
                foreach(EnhancedLink other in links)
                    if(other.Donor == donor && other.Receptor != first) { shared = true; break; }

                MapSet map = first.Map;
                IMapSetIO io = General.Map.FormatInterface;
                Vector2D a = donor.Start.Position, b = donor.End.Position;
                float length = Vector2D.Distance(a, b);
                int sides = (donor.Front != null ? 1 : 0) + (donor.Back != null ? 1 : 0);

                // Shared controls belong to other receptors too. A cramped
                // donor or exhausted geometry limit must not lose the wall.
                // Reuse the material link on both children instead of
                // modifying a shared donor or making a degenerate edge.
                if(shared || length < 2.0f || sides == 0 ||
                    map.Vertices.Count >= Math.Min(io.MaxVertices, 32768) ||
                    map.Linedefs.Count >= io.MaxLinedefs ||
                    map.Sidedefs.Count + sides > io.MaxSidedefs)
                {
                    second.AddEnhancedReference(EnhancedKind.Wall, donor);
                    continue;
                }

                // Keep at least one unit on either side of a small control
                // line. The authoring box need not match receptor dimensions.
                double u = Math.Max(1.0 / length, Math.Min(1.0 - 1.0 / length, t));
                Vector2D position = a + (b - a) * (float)u;
                int frontOffset = donor.Front == null ? 0 : donor.Front.OffsetX;
                int backOffset = donor.Back == null ? 0 : donor.Back.OffsetX;
                Vertex vertex = map.CreateVertex(position);
                if(vertex == null) return false;
                vertex.SnapToAccuracy();
                Linedef otherDonor = donor.Split(vertex, false);
                if(otherDonor == null) return false;

                // Keep automatically created control geometry out of the
                // selection/marking sets used to stitch the physical drawing.
                vertex.Marked = false;
                otherDonor.Marked = false;
                otherDonor.Selected = false;
                if(otherDonor.Front != null)
                {
                    otherDonor.Front.Marked = false;
                    otherDonor.Front.OffsetX = frontOffset + firstLength;
                }
                if(otherDonor.Back != null)
                {
                    otherDonor.Back.Marked = false;
                    otherDonor.Back.OffsetX = backOffset;
                    donor.Back.OffsetX = backOffset + secondLength;
                }
                donor.UpdateCache();
                otherDonor.UpdateCache();
                second.AddEnhancedReference(EnhancedKind.Wall, otherDonor);
            }
            return true;
        }

        // A new sector cut out of an existing receptor inherits all of its
        // surfaces. The shared cap donor is intentional: equal adjacent
        // volume donors compile without a wall along the new internal seam.
        // Don't inherit simply because MakeSector borrowed defaults from a
        // neighboring sector (for instance, an extension into the void).
        internal static void InheritSectorSplit(Sector source, Sector child, List<LinedefSide> boundary)
        {
            if(!Active || source == null || source.Map != General.Map.Map ||
                !source.HasEnhancedReferences || boundary.Count == 0) return;

            foreach(LinedefSide edge in boundary)
            {
                Sidedef side = edge.Front ? edge.Line.Front : edge.Line.Back;
                if(side != null)
                {
                    if(side.Sector != source) return;
                }
                else if(!source.Intersect(edge.Line.GetSidePoint(edge.Front))) return;
            }
            child.InheritEnhancedReferences(source);
            child.HashFloor = source.HashFloor;
            child.HashCeiling = source.HashCeiling;
        }

        public static void RemoveLinks(ICollection<EnhancedLink> links)
        {
            Require(Active, "Select Doom 64 Enhanced first.");
            if(links.Count == 0) return;
            // A floating sector comprises a cap relationship and separate
            // perimeter wall relationships. Removing only the caps would
            // leave the walls compiled as standalone wall bands.
            List<EnhancedLink> remove = new List<EnhancedLink>(links);
            HashSet<EnhancedReference> removing = new HashSet<EnhancedReference>();
            foreach(EnhancedLink link in links) removing.Add(link.Reference);
            List<EnhancedLink> sectorLinks = ResolveSectors(General.Map.Map);
            List<EnhancedLink> wallLinks = ResolveLinedefs(General.Map.Map);
            foreach(EnhancedLink link in links)
            {
                if(link.Kind != EnhancedKind.Volume) continue;
                Sector receptor = (Sector)link.Receptor, cap = (Sector)link.Donor;
                foreach(Sidedef side in receptor.Sidedefs)
                {
                    Sector adjacent = side.Other == null ? null : side.Other.Sector;
                    bool internalEdge = false;
                    foreach(EnhancedLink other in sectorLinks)
                    {
                        if(other.Kind != EnhancedKind.Volume || other.Receptor != adjacent || other.Donor != cap) continue;
                        // A formerly internal edge has no donated side. Do not
                        // create a broken partial volume by unlinking only one
                        // of its adjoining receptors.
                        Require(removing.Contains(other.Reference),
                            "Select and remove all adjoining sectors of this shared floating sector together.");
                        internalEdge = true;
                    }
                    if(internalEdge) continue;
                    foreach(EnhancedLink wall in wallLinks)
                    {
                        if(wall.Receptor != side.Line || removing.Contains(wall.Reference)) continue;
                        Linedef donor = (Linedef)wall.Donor;
                        if(!MatchesVolume(donor.Front, cap) && !MatchesVolume(donor.Back, cap)) continue;
                        // Do not unlink a wall still used by another volume
                        // on either side of this physical boundary.
                        bool inUse = false;
                        foreach(EnhancedLink other in sectorLinks)
                        {
                            if(other.Kind != EnhancedKind.Volume || removing.Contains(other.Reference) ||
                                (other.Receptor != receptor && other.Receptor != adjacent)) continue;
                            Sector otherCap = (Sector)other.Donor;
                            if(MatchesVolume(donor.Front, otherCap) || MatchesVolume(donor.Back, otherCap))
                            { inUse = true; break; }
                        }
                        if(!inUse && removing.Add(wall.Reference)) remove.Add(wall);
                    }
                }
            }
            General.Map.UndoRedo.CreateUndo("Remove surface links");
            foreach(EnhancedLink link in remove)
                if(!link.Receptor.IsDisposed) link.Receptor.RemoveEnhancedReference(link.Reference);
            General.Map.IsChanged = true;
        }

        private static bool MatchesVolume(Sidedef side, Sector cap)
        {
            return side != null && (side.Sector == cap ||
                (side.Sector.FloorHeight == cap.FloorHeight && side.Sector.CeilHeight == cap.CeilHeight));
        }

        private static void Require(bool condition, string message)
        {
            if(!condition) throw new InvalidOperationException(message);
        }
        private static bool Blank(string name)
        {
            return string.IsNullOrEmpty(name) || name == "-" || name == "?" ||
                string.Equals(name, "BLANK", StringComparison.OrdinalIgnoreCase);
        }
        private static bool BlankMiddle(Sidedef side)
        {
            if(string.Equals(side.MiddleTexture, "BLANK", StringComparison.OrdinalIgnoreCase)) return true;
            if(!Blank(side.MiddleTexture)) return false;
            // The WAD writer retains unresolved original hashes; known old
            // textures are replaced by NONE when the mapper clears the name.
            uint hash = side.HashTexMid;
            return hash == 0 || hash == 111 || hash == 58801 ||
                General.Map.TextureHashKey.Contains(hash);
        }
        private static bool HasPlane(Sector sector)
        {
            foreach(EnhancedReference reference in sector.EnhancedReferences)
                if(reference.Kind == EnhancedKind.Floor || reference.Kind == EnhancedKind.Ceiling) return true;
            return false;
        }
        private static bool IsSurfaceDonor(MapElement element)
        {
            foreach(EnhancedLink link in GetLinks(element))
                if(link.Donor == element) return true;
            return false;
        }
        private static bool IsWallControl(Sector sector, List<EnhancedLink> walls)
        {
            foreach(EnhancedLink link in walls)
            {
                Linedef line = (Linedef)link.Donor;
                if((line.Front != null && line.Front.Sector == sector) ||
                   (line.Back != null && line.Back.Sector == sector)) return true;
            }
            return false;
        }
        private static HashSet<string> PlaneKeys(Sector sector)
        {
            HashSet<string> keys = new HashSet<string>();
            foreach(EnhancedReference reference in sector.EnhancedReferences)
                if(reference.Kind == EnhancedKind.Floor || reference.Kind == EnhancedKind.Ceiling)
                    keys.Add(reference.Kind.ToString() + reference.Donor);
            return keys;
        }
        private static List<HashSet<Sector>> Components(HashSet<Sector> selection)
        {
            HashSet<Sector> pending = new HashSet<Sector>(selection);
            List<HashSet<Sector>> result = new List<HashSet<Sector>>();
            foreach(Sector seed in selection)
            {
                if(!pending.Remove(seed)) continue;
                HashSet<Sector> component = new HashSet<Sector>();
                Queue<Sector> queue = new Queue<Sector>();
                queue.Enqueue(seed); component.Add(seed);
                while(queue.Count > 0)
                {
                    Sector sector = queue.Dequeue();
                    foreach(Sidedef side in sector.Sidedefs)
                        if(side.Other != null && pending.Remove(side.Other.Sector))
                        {
                            component.Add(side.Other.Sector); queue.Enqueue(side.Other.Sector);
                        }
                }
                result.Add(component);
            }
            return result;
        }
        private static List<Sidedef> Boundary(HashSet<Sector> selection)
        {
            List<Sidedef> result = new List<Sidedef>();
            foreach(Sector sector in selection)
                foreach(Sidedef side in sector.Sidedefs)
                    if(side.Other == null || !selection.Contains(side.Other.Sector)) result.Add(side);
            return result;
        }
        private static void Bounds(HashSet<Sector> component, out int low, out int high)
        {
            low = short.MaxValue; high = short.MinValue;
            foreach(Sector sector in component)
            {
                low = Math.Min(low, sector.FloorHeight);
                high = Math.Max(high, sector.CeilHeight);
            }
        }
        private static HashSet<Sector> CheckSelection(ICollection<Sector> sectors)
        {
            Require(Active && sectors.Count > 0, "Select at least one receptor sector in Doom 64 Enhanced mode.");
            HashSet<Sector> selected = new HashSet<Sector>(sectors);
            List<EnhancedLink> walls = ResolveLinedefs(General.Map.Map);
            foreach(Sector sector in selected)
                Require(!sector.IsDisposed && sector.Sidedefs.Count > 0 && !IsSurfaceDonor(sector) &&
                    !IsWallControl(sector, walls), "Select physical receptor sectors, not Surface Sectors or wall controls.");
            return selected;
        }

        // Inclusive range for plane height or volume bottom/top.
        // False planes use receptor heights, not the surrounding sector floor.
        // Connected plane receptors still need a common stack.
        public static void SectorHeightRange(ICollection<Sector> sectors, bool volume, out int low, out int high)
        {
            HashSet<Sector> selected = CheckSelection(sectors);
            low = short.MinValue; high = short.MaxValue;
            if(volume)
            {
                foreach(Sector sector in selected)
                {
                    low = Math.Max(low, sector.FloorHeight + 1);
                    high = Math.Min(high, sector.CeilHeight - 1);
                    int count = 0;
                    foreach(EnhancedReference reference in sector.EnhancedReferences)
                        if(reference.Kind == EnhancedKind.Volume) count++;
                    Require(count < MaxSurfaces, "A receptor supports at most eight volumes.");
                }
                List<Sidedef> boundary = Boundary(selected);
                Require(boundary.Count > 0, "The volume needs an exposed boundary.");
                foreach(Sidedef side in boundary)
                {
                    Require(side.Other != null && side.Line.IsFlagSet(General.Map.Config.DoubleSidedFlag),
                        "A floating sector needs a two-sided perimeter inside a physical room.");
                    Sector other = side.Other.Sector;
                    Require(side.Sector.FloorHeight == other.FloorHeight && side.Sector.CeilHeight == other.CeilHeight &&
                        PlaneKeys(side.Sector).SetEquals(PlaneKeys(other)),
                        "A floating sector must have the same physical heights and false-plane stack on both sides of its perimeter.");
                    Require(BlankMiddle(side) && BlankMiddle(side.Other),
                        "Clear the physical middle textures on the volume perimeter first.");
                }
            }
            else
            {
                foreach(HashSet<Sector> component in Components(selected))
                {
                    int f, c; Bounds(component, out f, out c);
                    low = Math.Max(low, f + 1); high = Math.Min(high, c - 1);
                    HashSet<string> keys = null;
                    foreach(Sector sector in component)
                    {
                        HashSet<string> next = PlaneKeys(sector);
                        Require(next.Count < MaxSurfaces, "A receptor supports at most eight false planes.");
                        if(keys == null) keys = next;
                        else Require(keys.SetEquals(next), "Select sectors that already share the same false-plane stack.");
                    }
                    foreach(Sidedef side in Boundary(component))
                    {
                        if(side.Other == null) continue; // enclosed one-sided wall
                        Require(!HasPlane(side.Other.Sector),
                            "Select all adjoining false-surface receptors so they retain the same surface stack.");
                        foreach(EnhancedLink link in GetLinks(side.Sector))
                            Require(link.Receptor != side.Sector || link.Kind != EnhancedKind.Volume,
                                "Select the surrounding physical sectors as well as floating-sector receptors.");
                        foreach(EnhancedLink link in GetLinks(side.Other.Sector))
                            Require(link.Receptor != side.Other.Sector || link.Kind != EnhancedKind.Volume,
                                "Select the floating-sector receptor along with its surrounding sectors.");
                    }
                }
            }
            Require(low <= high && (!volume || low < high), "There is no valid vertical space for this surface.");
        }

        // A small detached box just outside the authored map. Try all four
        // edges, reserving the signed-coordinate margin used by BSP64 Enhanced.
        private static Vector2D ControlPosition(int width)
        {
            float minx = float.MaxValue, miny = float.MaxValue, maxx = float.MinValue, maxy = float.MinValue;
            foreach(Vertex vertex in General.Map.Map.Vertices)
            {
                Vector2D p = vertex.Position;
                minx = Math.Min(minx, p.x); maxx = Math.Max(maxx, p.x);
                miny = Math.Min(miny, p.y); maxy = Math.Max(maxy, p.y);
            }
            int left = (int)Math.Floor(minx / Size) * Size;
            int right = (int)Math.Ceiling(maxx / Size) * Size;
            int bottom = (int)Math.Floor(miny / Size) * Size;
            int top = (int)Math.Ceiling(maxy / Size) * Size;
            Vector2D[] choices = { new Vector2D(right + Size, top - width), new Vector2D(left - Size - width, top - width),
                new Vector2D(right - width, top + Size), new Vector2D(right - width, bottom - Size - width) };
            foreach(Vector2D p in choices)
            {
                double x0 = Math.Min(minx, p.x), x1 = Math.Max(maxx, p.x + width);
                double y0 = Math.Min(miny, p.y), y1 = Math.Max(maxy, p.y + width);
                if(p.x >= General.Map.Config.LeftBoundary && p.x + width <= General.Map.Config.RightBoundary &&
                    p.y >= General.Map.Config.BottomBoundary && p.y + width <= General.Map.Config.TopBoundary &&
                    x0 >= -32640 && x1 <= 32639 && y0 >= -32752 && y1 <= 32751 &&
                    x1 - x0 + 128 < 32768 && y1 - y0 < 32768) return p;
            }
            throw new InvalidOperationException("Not enough safe off-map space for another Surface Sector.");
        }
        private static void Capacity(int edges, bool pair)
        {
            MapSet map = General.Map.Map;
            IMapSetIO io = General.Map.FormatInterface;
            Require(map.Vertices.Count + edges <= io.MaxVertices &&
                map.Linedefs.Count + edges <= io.MaxLinedefs &&
                map.Sectors.Count + 1 <= Math.Min(io.MaxSectors, 32767) &&
                map.Sidedefs.Count + edges * (pair ? 2 : 1) <= io.MaxSidedefs,
                "The map is too close to the native geometry limits.");
        }
        private static string Texture(string preferred, string fallback)
        {
            if(!Blank(preferred)) return preferred;
            return !Blank(fallback) ? fallback : "CASF07";
        }
        private static Sector NewSector(Sector template, int lo, int hi)
        {
            Sector result = General.Map.Map.CreateSector();
            Require(result != null, "Could not create Surface Sector.");
            template.CopyPropertiesTo(result);
            result.ClearFlags();
            result.Tag = 0; result.Effect = 0;
            result.FloorHeight = lo; result.CeilHeight = hi;
            result.SetFloorTexture(Texture(template.FloorTexture, General.Settings.DefaultFloorTexture));
            result.SetCeilTexture(Texture(template.CeilTexture, General.Settings.DefaultCeilingTexture));
            result.HashFloor = 0; result.HashCeiling = 0;
            return result;
        }
        private static Vertex NewVertex(Vector2D p)
        {
            Vertex v = General.Map.Map.CreateVertex(p);
            Require(v != null, "Could not create surface control vertex.");
            return v;
        }
        private static void SetStyle(Sidedef side, string texture, bool blank)
        {
            // Use the middle texture as the editable wall material.
            // The compiler also accepts the relevant upper/lower slots.
            string t = blank ? "BLANK" : texture;
            side.Update(0, 0, "BLANK", t, "BLANK");
        }
        private static Linedef NewLine(Vertex a, Vertex b, Sector front, Sector back, string texture, bool blankFront, bool blankBack)
        {
            MapSet map = General.Map.Map;
            Linedef line = map.CreateLinedef(a, b);
            Require(line != null, "Could not create Surface Linedef.");
            Sidedef sd = map.CreateSidedef(line, true, front);
            Require(sd != null, "Could not create front Surface Sidedef.");
            SetStyle(sd, texture, blankFront);
            if(back != null)
            {
                sd = map.CreateSidedef(line, false, back);
                Require(sd != null, "Could not create back Surface Sidedef.");
                SetStyle(sd, texture, blankBack);
            }
            line.ApplySidedFlags();
            // A two-sided control boundary must not be a physical blocking wall.
            if(back != null) line.SetFlag("8388608", true); // Apply Wall Gradients
            return line;
        }
        private sealed class Controls
        {
            public Sector Primary;
            public readonly List<Linedef> Lines = new List<Linedef>();
        }

        // A single clockwise closed outline. Every donated line has real
        // front/back sidedefs, both pointing at the SAME Surface Sector.
        // Each receptor perimeter edge gets its own editable donor line,
        // preserving front -> front and back -> back without flipping the
        // original receptor or its gameplay actions.
        private static Controls MakeControls(Sector template, Vector2D p, int lo, int hi,
            int segments, bool paired, IList<Sidedef> boundary, string texture)
        {
            Controls result = new Controls();
            Sector s = result.Primary = NewSector(template, lo, hi);
            int width = Math.Max(Size, segments * 8);
            Vector2D[] corners = { p, p + new Vector2D(0, width),
                p + new Vector2D(width, width), p + new Vector2D(width, 0) };
            List<Vertex> vertices = new List<Vertex>();
            for(int side = 0; side < 4; side++)
                for(int j = 0; j < segments; j++)
                {
                    int offset = j * width / segments;
                    Vector2D direction = (corners[(side + 1) % 4] - corners[side]) / width;
                    vertices.Add(NewVertex(corners[side] + direction * offset));
                }
            for(int i = 0; i < vertices.Count; i++)
            {
                // The inside is deliberately blank on newly created volumes;
                // editing this donor line's middle textures independently
                // enables or hides either face of its receptor.
                bool blankFront = boundary != null && i < boundary.Count && boundary[i].IsFront;
                bool blankBack = boundary != null && !blankFront;
                result.Lines.Add(NewLine(vertices[i], vertices[(i + 1) % vertices.Count],
                    s, paired ? s : null, texture, blankFront, blankBack));
            }
            return result;
        }
        private static void Commit(string description, Action operation)
        {
            MapSet map = General.Map.Map;
            General.Map.UndoRedo.CreateUndo(description);
            map.BeginAddRemove();
            try { operation(); }
            catch
            {
                map.EndAddRemove();
                General.Map.UndoRedo.WithdrawUndo();
                throw;
            }
            map.EndAddRemove();
            map.Update();
            General.Map.Data.UpdateUsedTextures();
            General.Map.IsChanged = true;
        }

        private static void Block(bool[] occupied, int min, int low, int high)
        {
            for(int i = Math.Max(min, low); i <= Math.Min(min + occupied.Length - 1, high); i++)
                occupied[i - min] = true;
        }

        private static void DefaultRange(bool[] occupied, int min, bool band, out int low, out int high)
        {
            int start = 0, best = -1, length = 0;
            while(start < occupied.Length)
            {
                if(occupied[start]) { start++; continue; }
                int end = start + 1;
                while(end < occupied.Length && !occupied[end]) end++;
                if(end - start > length) { best = start; length = end - start; }
                start = end;
            }
            Require(length >= (band ? 2 : 1), "There is no unused vertical space for another surface.");
            if(band)
            {
                low = min + best + (length - 1) / 3;
                high = Math.Max(low + 1, min + best + (length - 1) * 2 / 3);
            }
            else low = high = min + best + (length - 1) / 2;
        }

        private static void BlockWallLinks(bool[] occupied, int min, Linedef line)
        {
            foreach(EnhancedLink link in GetLinks(line))
                if(link.Receptor == line)
                {
                    Linedef donor = (Linedef)link.Donor;
                    foreach(Sidedef style in new Sidedef[] { donor.Front, donor.Back })
                        if(style != null && (!Blank(style.LowTexture) || !Blank(style.MiddleTexture)))
                            Block(occupied, min, style.Sector.FloorHeight, style.Sector.CeilHeight);
                }
        }

        public static Sector CreateSectorSurface(ICollection<Sector> sectors, EnhancedKind kind)
        {
            bool volume = kind == EnhancedKind.Volume;
            int min, max, low, high;
            SectorHeightRange(sectors, volume, out min, out max);
            bool[] occupied = new bool[max - min + 1];
            foreach(Sector sector in sectors)
                foreach(EnhancedLink link in GetLinks(sector))
                {
                    if(link.Receptor != sector) continue;
                    Sector donor = (Sector)link.Donor;
                    if(link.Kind == EnhancedKind.Volume && volume)
                        Block(occupied, min, donor.FloorHeight, donor.CeilHeight);
                    else if(link.Kind == EnhancedKind.Volume)
                    {
                        Block(occupied, min, donor.FloorHeight, donor.FloorHeight);
                        Block(occupied, min, donor.CeilHeight, donor.CeilHeight);
                    }
                    else
                    {
                        int z = link.Kind == EnhancedKind.Ceiling ? donor.CeilHeight : donor.FloorHeight;
                        Block(occupied, min, z, z);
                    }
                }
            if(volume)
                foreach(Sidedef side in Boundary(new HashSet<Sector>(sectors)))
                {
                    foreach(EnhancedLink link in GetLinks(side.Other.Sector))
                        if(link.Receptor == side.Other.Sector && link.Kind == EnhancedKind.Volume)
                        {
                            Sector donor = (Sector)link.Donor;
                            Block(occupied, min, donor.FloorHeight, donor.CeilHeight);
                        }
                    BlockWallLinks(occupied, min, side.Line);
                }
            DefaultRange(occupied, min, volume, out low, out high);
            return CreateSectorSurface(sectors, kind, low, high);
        }

        public static Linedef CreateWallSurface(ICollection<Linedef> lines)
        {
            int min, max, low, high;
            WallHeightRange(lines, out min, out max);
            bool[] occupied = new bool[max - min + 1];
            foreach(Linedef line in lines) BlockWallLinks(occupied, min, line);
            DefaultRange(occupied, min, true, out low, out high);
            return CreateWallSurface(lines, low, high, true);
        }

        public static Sector CreateSectorSurface(ICollection<Sector> sectors, EnhancedKind kind, int low, int high)
        {
            Require(kind != EnhancedKind.Wall, "Use Linedefs Mode to create a wall surface.");
            bool volume = kind == EnhancedKind.Volume;
            int min, max; SectorHeightRange(sectors, volume, out min, out max);
            Require(low >= min && low <= max && (!volume || (high > low && high <= max)), "Surface heights must be inside the allowed range.");
            HashSet<Sector> selection = new HashSet<Sector>(sectors);
            List<Sidedef> boundary = Boundary(selection);
            Sector template = null;
            foreach(Sector sector in sectors)
            {
                if(template == null) template = sector;
                foreach(EnhancedLink link in GetLinks(sector))
                {
                    if(link.Receptor != sector) continue;
                    Sector donor = (Sector)link.Donor;
                    if(link.Kind == EnhancedKind.Volume)
                        Require(volume ? high < donor.FloorHeight || low > donor.CeilHeight :
                            low != donor.FloorHeight && low != donor.CeilHeight,
                            "The new surface conflicts with an existing volume.");
                    else
                    {
                        int h = link.Kind == EnhancedKind.Floor ? donor.FloorHeight : donor.CeilHeight;
                        Require(volume ? h != low && h != high : low != h, "The new plane would coincide with an existing plane.");
                    }
                }
            }
            if(volume)
                foreach(Sidedef side in boundary)
                {
                    foreach(EnhancedLink link in GetLinks(side.Other.Sector))
                        if(link.Receptor == side.Other.Sector && link.Kind == EnhancedKind.Volume)
                        {
                            Sector donor = (Sector)link.Donor;
                            Require(high <= donor.FloorHeight || low >= donor.CeilHeight,
                                "The new volume overlaps an adjacent volume.");
                        }
                    foreach(EnhancedLink link in GetLinks(side.Line))
                        if(link.Receptor == side.Line)
                        {
                            Linedef donor = (Linedef)link.Donor;
                            Sidedef[] styles = { donor.Front, donor.Back };
                            foreach(Sidedef style in styles)
                                if(style != null && (!Blank(style.LowTexture) || !Blank(style.MiddleTexture)))
                                    Require(high <= style.Sector.FloorHeight || low >= style.Sector.CeilHeight,
                                        "The new volume overlaps an existing wall band on its perimeter.");
                        }
                }
            int segments = volume ? Math.Max(1, (boundary.Count + 3) / 4) : 1;
            int width = Math.Max(Size, segments * 8);
            Capacity(segments * 4, volume);
            Vector2D position = ControlPosition(width);
            string wallTexture = Texture(General.Settings.DefaultTexture, template.FloorTexture);
            Controls controls = null;
            int controlLow = kind == EnhancedKind.Ceiling ? Math.Max(short.MinValue, low - 8) : low;
            int controlHigh = volume ? high : kind == EnhancedKind.Ceiling ? low : Math.Min(short.MaxValue, low + 8);
            Commit(volume ? "Create floating sector" : "Create false surface", delegate
            {
                controls = MakeControls(template, position, controlLow, controlHigh, segments, volume,
                    volume ? boundary : null, wallTexture);
                foreach(Sector sector in sectors) sector.AddEnhancedReference(kind, controls.Primary);
                if(volume)
                    for(int i = 0; i < boundary.Count; i++)
                        boundary[i].Line.AddEnhancedReference(EnhancedKind.Wall, controls.Lines[i]);
            });
            return controls.Primary;
        }

        public static void WallHeightRange(ICollection<Linedef> lines, out int low, out int high)
        {
            Require(Active && lines.Count > 0, "Select at least one receptor linedef in Doom 64 Enhanced mode.");
            low = short.MinValue; high = short.MaxValue;
            foreach(Linedef line in lines)
            {
                Require(!line.IsDisposed && line.Front != null && line.Back != null &&
                    line.IsFlagSet(General.Map.Config.DoubleSidedFlag) && !IsSurfaceDonor(line),
                    "Select two-sided physical receptor linedefs, not Surface Linedefs.");
                Sector front = line.Front.Sector, back = line.Back.Sector;
                // This first dialog creates standalone trimmed bands. Existing
                // false-surface/volume wall links can still be edited and unlinked.
                Require(!HasPlane(front) && !HasPlane(back),
                    "Create Wall Surface currently supports standalone bands. Edit existing false-surface wall donors directly.");
                foreach(EnhancedLink link in GetLinks(front))
                    Require(link.Receptor != front || link.Kind != EnhancedKind.Volume, "Edit the existing floating sector's wall donor instead.");
                foreach(EnhancedLink link in GetLinks(back))
                    Require(link.Receptor != back || link.Kind != EnhancedKind.Volume, "Edit the existing floating sector's wall donor instead.");
                Require(front.FloorHeight == back.FloorHeight && front.CeilHeight == back.CeilHeight,
                    "Standalone wall bands require equal physical heights on both sides.");
                Require(BlankMiddle(line.Front) && BlankMiddle(line.Back), "Clear the receptor's physical middle textures first.");
                low = Math.Max(low, front.FloorHeight); high = Math.Min(high, front.CeilHeight);
            }
            Require(high > low, "There is no common vertical space for these wall bands.");
        }
        public static Linedef CreateWallSurface(ICollection<Linedef> lines, int low, int high, bool twoSided)
        {
            int min, max; WallHeightRange(lines, out min, out max);
            Require(low >= min && high <= max && low < high, "Wall band heights must be inside the allowed range.");
            Sector template = null;
            foreach(Linedef line in lines)
            {
                if(template == null) template = line.Front.Sector;
                foreach(EnhancedLink link in GetLinks(line))
                    if(link.Receptor == line)
                    {
                        Linedef donor = (Linedef)link.Donor;
                        Sidedef[] sides = { donor.Front, twoSided ? donor.Back : null };
                        foreach(Sidedef side in sides)
                            if(side != null && (!Blank(side.LowTexture) || !Blank(side.MiddleTexture)))
                                Require(high <= side.Sector.FloorHeight || low >= side.Sector.CeilHeight,
                                    "The new wall band overlaps an existing wall on the same side.");
                    }
            }
            Capacity(4, twoSided); Vector2D position = ControlPosition(Size);
            string texture = Texture(General.Settings.DefaultTexture, template.FloorTexture);
            Linedef result = null;
            Commit("Create wall surface", delegate
            {
                Controls controls = MakeControls(template, position, low, high, 1, twoSided, null, texture);
                result = controls.Lines[0];
                foreach(Linedef line in lines) line.AddEnhancedReference(EnhancedKind.Wall, result);
            });
            return result;
        }
    }
}
