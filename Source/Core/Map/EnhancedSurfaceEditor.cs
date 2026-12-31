// Creation of authoring controls and direct ENHANCED FS2 links.
// No generated BSP geometry is edited here.
using System;
using System.Collections.Generic;
using System.Drawing;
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
                Kind == EnhancedKind.Wall ? "Wall surface" : "False flat (" + Kind.ToString().ToLowerInvariant() + ")";
            return type + " " + Receptor.Index + "  ->  " + type + " " + Donor.Index + "   " + role;
        }
    }

    public static class EnhancedSurfaceEditor
    {
        private const int Size = 32;
        // Sequence Starter needs actual sector adjacency; it is not a local
        // lighting effect that can be reproduced by a render-only sector.
        public static bool IsSurfaceLightEffect(int effect)
        {
            return effect != 205 && SectorGlow.IsLightEffect(effect);
        }
        public static bool Active
        {
            get { return General.Map != null && General.Map.FormatInterface is Doom64EnhancedMapSetIO; }
        }

        // Resolve stable editor identities, not indices or gameplay tags.
        // During StitchGeometry, BeginAddRemove deliberately forbids
        // enumerating the geometry collections. Their active Count and
        // indexed MapSet getters remain valid. Resolve both passes before
        // making any further geometry changes, without unlocking the map.
        private static List<EnhancedLink> Resolve<T>(int count, Func<int, T> getElement,
            HashSet<string> donorFilter = null) where T : MapElement
        {
            Dictionary<string, T> donors = new Dictionary<string, T>();
            List<EnhancedLink> result = new List<EnhancedLink>();
            for(int i = 0; i < count; i++)
            {
                T element = getElement(i);
                if(element != null && !element.IsDisposed && element.EnhancedIdentity.Length != 0 &&
                    (donorFilter == null || donorFilter.Contains(element.EnhancedIdentity)))
                    donors[element.EnhancedIdentity] = element;
            }
            for(int i = 0; i < count; i++)
            {
                T element = getElement(i);
                if(element != null && !element.IsDisposed && element.HasEnhancedReferences)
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

        private static List<EnhancedLink> ResolveLinedefs(MapSet map, HashSet<string> donorFilter = null)
        {
            return Resolve<Linedef>(map.Linedefs.Count, map.GetLinedefByIndex, donorFilter);
        }

        // A renderer or other bulk consumer should resolve the map once, not
        // rescan all identities for every sector and linedef it displays.
        public static List<EnhancedLink> GetAllLinks()
        {
            List<EnhancedLink> result = new List<EnhancedLink>();
            if(!Active) return result;
            result.AddRange(ResolveSectors(General.Map.Map));
            result.AddRange(ResolveLinedefs(General.Map.Map));
            return result;
        }

        private static bool CanHaveLinks(MapElement element)
        {
            return element != null && !element.IsDisposed &&
                (element.HasEnhancedReferences || element.EnhancedIdentity.Length != 0);
        }

        public static List<EnhancedLink> GetLinks(MapElement element)
        {
            List<EnhancedLink> result = new List<EnhancedLink>();
            if(!Active || !CanHaveLinks(element)) return result;
            List<EnhancedLink> links = element is Sector ? ResolveSectors(General.Map.Map) :
                ResolveLinedefs(General.Map.Map);
            foreach(EnhancedLink link in links)
                if(link.Receptor == element || link.Donor == element) result.Add(link);
            return result;
        }

        // An operation-local index preserves the original resolution order.
        // Never retain it across a geometry change, undo, or modal dialog.
        private sealed class LinkIndex
        {
            public readonly List<EnhancedLink> All;
            private readonly Dictionary<MapElement, List<EnhancedLink>> byElement =
                new Dictionary<MapElement, List<EnhancedLink>>();
            private static readonly EnhancedLink[] Empty = new EnhancedLink[0];

            public LinkIndex(List<EnhancedLink> links)
            {
                All = links;
                foreach(EnhancedLink link in links)
                {
                    Add(link.Receptor, link);
                    if(link.Donor != link.Receptor) Add(link.Donor, link);
                }
            }

            private void Add(MapElement element, EnhancedLink link)
            {
                List<EnhancedLink> list;
                if(!byElement.TryGetValue(element, out list))
                {
                    list = new List<EnhancedLink>();
                    byElement.Add(element, list);
                }
                list.Add(link);
            }

            public IEnumerable<EnhancedLink> Get(MapElement element)
            {
                List<EnhancedLink> list;
                return element != null && byElement.TryGetValue(element, out list) ?
                    (IEnumerable<EnhancedLink>)list : Empty;
            }

            public bool IsDonor(MapElement element)
            {
                foreach(EnhancedLink link in Get(element))
                    if(link.Donor == element) return true;
                return false;
            }
        }

        private sealed class SurfaceLookup
        {
            private LinkIndex sectors, walls;
            public LinkIndex Sectors
            {
                get { return sectors ?? (sectors = new LinkIndex(ResolveSectors(General.Map.Map))); }
            }
            public LinkIndex Walls
            {
                get { return walls ?? (walls = new LinkIndex(ResolveLinedefs(General.Map.Map))); }
            }

            public IEnumerable<EnhancedLink> Get(MapElement element)
            {
                return element is Sector ? Sectors.Get(element) : Walls.Get(element);
            }
        }

        // Keep the Surface Links dialog's selection order and original
        // duplicate-display suppression without resolving the map per item.
        public static List<EnhancedLink> GetSelectionLinks<T>(IEnumerable<T> selection) where T : MapElement
        {
            List<EnhancedLink> result = new List<EnhancedLink>();
            if(!Active) return result;
            SurfaceLookup lookup = new SurfaceLookup();
            HashSet<string> seen = new HashSet<string>();
            foreach(T element in selection)
            {
                if(!CanHaveLinks(element)) continue;
                foreach(EnhancedLink link in lookup.Get(element))
                    if(seen.Add(link.ToString())) result.Add(link);
            }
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

            // Only donors used by this receptor's wall links can affect
            // the split. Resolve all their users before changing geometry.
            HashSet<string> donorFilter = new HashSet<string>();
            foreach(EnhancedReference reference in first.EnhancedReferences)
                if(reference.Kind == EnhancedKind.Wall) donorFilter.Add(reference.Donor);
            if(donorFilter.Count == 0) return true;

            List<EnhancedLink> links = ResolveLinedefs(first.Map, donorFilter);
            HashSet<MapElement> sharedDonors = new HashSet<MapElement>();
            foreach(EnhancedLink link in links)
                if(link.Receptor != first) sharedDonors.Add(link.Donor);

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
                bool shared = donor.HasEnhancedReferences || sharedDonors.Contains(donor);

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

        // Reuse a live donor identity without creating any additional control
        // geometry. Existing relationships (including other surface kinds)
        // are left intact. Duplicate links are a no-op, including for undo.
        private static int LinkExisting<T>(ICollection<T> receptors, MapElement donor, EnhancedKind kind,
            LinkIndex links) where T : MapElement
        {
            HashSet<MapElement> linked = new HashSet<MapElement>();
            if(donor != null && !donor.IsDisposed)
                foreach(EnhancedLink link in links.Get(donor))
                    if(link.Donor == donor && link.Kind == kind) linked.Add(link.Receptor);
            Require(linked.Count > 0, "The selected donor is no longer linked to a surface of this kind.");
            List<T> add = new List<T>();
            foreach(T receptor in receptors)
            {
                Require(receptor != donor, "A surface cannot link to itself.");
                if(linked.Add(receptor)) add.Add(receptor);
            }
            if(add.Count == 0) return 0;
            Commit("Link existing surface", delegate
            {
                foreach(T receptor in add) receptor.AddEnhancedReference(kind, donor);
            });
            return add.Count;
        }

        public static int LinkExistingSectorSurface(ICollection<Sector> sectors, Sector donor, EnhancedKind kind)
        {
            Require(kind == EnhancedKind.Floor || kind == EnhancedKind.Ceiling || kind == EnhancedKind.Volume,
                "Select an existing sector surface.");
            int low, high;
            SurfaceLookup lookup = new SurfaceLookup();
            SectorHeightRange(sectors, kind == EnhancedKind.Volume, lookup, out low, out high);
            // A volume shares caps only here. Explicit wall links remain
            // independent, because their orientation is mapper-controlled.
            return LinkExisting(sectors, donor, kind, lookup.Sectors);
        }

        public static int LinkExistingWallSurface(ICollection<Linedef> lines, Linedef donor)
        {
            int low, high;
            SurfaceLookup lookup = new SurfaceLookup();
            WallHeightRange(lines, lookup, out low, out high);
            return LinkExisting(lines, donor, EnhancedKind.Wall, lookup.Walls);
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
            SurfaceLookup lookup = new SurfaceLookup();
            List<EnhancedLink> volumes = new List<EnhancedLink>();
            foreach(EnhancedLink link in links)
            {
                if(link.Kind != EnhancedKind.Volume) continue;
                Sector receptor = (Sector)link.Receptor, cap = (Sector)link.Donor;
                foreach(Sidedef side in receptor.Sidedefs)
                {
                    Sector adjacent = side.Other == null ? null : side.Other.Sector;
                    volumes.Clear();
                    AddReceptorVolumes(volumes, lookup.Sectors, receptor);
                    if(adjacent != receptor) AddReceptorVolumes(volumes, lookup.Sectors, adjacent);

                    // A shared internal edge has no wall donation.
                    // Unlinking one receptor may expose an open side; that
                    // is a valid mapper choice, not malformed WAD data.
                    bool internalEdge = false;
                    foreach(EnhancedLink other in volumes)
                        if(other.Receptor == adjacent && other.Donor == cap)
                        { internalEdge = true; break; }
                    if(internalEdge) continue;

                    // The index preserves the original wall link order for
                    // this edge. Volume checks need only its two receptors.
                    IEnumerable<EnhancedLink> walls = lookup.Walls.Get(side.Line);
                    foreach(EnhancedLink wall in walls)
                    {
                        if(wall.Receptor != side.Line || removing.Contains(wall.Reference)) continue;
                        Linedef donor = (Linedef)wall.Donor;
                        bool direct = OwnsVolumeWall(donor, cap);
                        if(!direct)
                        {
                            if(!MatchesVolume(donor.Front, cap) && !MatchesVolume(donor.Back, cap)) continue;
                            // Equal heights alone no longer identify a volume.
                            // Keep legacy range-only matches only when neither
                            // this wall nor the cap has a direct association
                            // on the same boundary.
                            bool identified = false;
                            foreach(EnhancedLink other in volumes)
                                if(OwnsVolumeWall(donor, (Sector)other.Donor))
                                { identified = true; break; }
                            if(!identified)
                                foreach(EnhancedLink other in walls)
                                    if(other.Receptor == side.Line && OwnsVolumeWall((Linedef)other.Donor, cap))
                                    { identified = true; break; }
                            if(identified) continue;
                        }
                        // Do not unlink a wall still used by another volume
                        // on either side of this physical boundary.
                        bool inUse = false;
                        foreach(EnhancedLink other in volumes)
                        {
                            if(removing.Contains(other.Reference)) continue;
                            Sector otherCap = (Sector)other.Donor;
                            if(OwnsVolumeWall(donor, otherCap) || (!direct &&
                                (MatchesVolume(donor.Front, otherCap) || MatchesVolume(donor.Back, otherCap))))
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

        private static void AddReceptorVolumes(List<EnhancedLink> volumes, LinkIndex sectors, Sector receptor)
        {
            foreach(EnhancedLink link in sectors.Get(receptor))
                if(link.Receptor == receptor && link.Kind == EnhancedKind.Volume) volumes.Add(link);
        }

        private static bool OwnsVolumeWall(Linedef donor, Sector cap)
        {
            return (donor.Front != null && donor.Front.Sector == cap) ||
                (donor.Back != null && donor.Back.Sector == cap);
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
        private static HashSet<Sector> WallControlSectors(List<EnhancedLink> walls)
        {
            HashSet<Sector> result = new HashSet<Sector>();
            foreach(EnhancedLink link in walls)
            {
                Linedef line = (Linedef)link.Donor;
                if(line.Front != null) result.Add(line.Front.Sector);
                if(line.Back != null) result.Add(line.Back.Sector);
            }
            return result;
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
        private static HashSet<Sector> CheckSelection(ICollection<Sector> sectors, SurfaceLookup lookup)
        {
            Require(Active && sectors.Count > 0, "Select at least one receptor sector in Doom 64 Enhanced mode.");
            HashSet<Sector> selected = new HashSet<Sector>(sectors);
            HashSet<Sector> controls = WallControlSectors(lookup.Walls.All);
            foreach(Sector sector in selected)
                Require(!sector.IsDisposed && sector.Sidedefs.Count > 0 && !lookup.Sectors.IsDonor(sector) &&
                    !controls.Contains(sector), "Select physical receptor sectors, not Surface Sectors or wall controls.");
            return selected;
        }

        // Physical heights suggest convenient initial values, not a
        // validity constraint. The mapper may edit the donor to any
        // representable height, including coincident or inverted caps.
        public static void SectorHeightRange(ICollection<Sector> sectors, bool volume, out int low, out int high)
        {
            SectorHeightRange(sectors, volume, new SurfaceLookup(), out low, out high);
        }

        private static void SectorHeightRange(ICollection<Sector> sectors, bool volume, SurfaceLookup lookup,
            out int low, out int high)
        {
            HashSet<Sector> selected = CheckSelection(sectors, lookup);
            low = short.MinValue; high = short.MaxValue;
            int min = short.MaxValue, max = short.MinValue;
            foreach(Sector sector in selected)
            {
                min = Math.Min(min, Math.Min(sector.FloorHeight, sector.CeilHeight));
                max = Math.Max(max, Math.Max(sector.FloorHeight, sector.CeilHeight));
                if(volume)
                {
                    low = Math.Max(low, sector.FloorHeight);
                    high = Math.Min(high, sector.CeilHeight);
                }
            }
            if(volume)
            {
                // One-sided perimeter edges are fine; contradictory
                // sidedef flags are still malformed physical geometry.
                foreach(Sidedef side in Boundary(selected))
                    Require(side.Line.IsFlagSet(General.Map.Config.DoubleSidedFlag) == (side.Other != null),
                        "The two-sided flag does not match the receptor's actual sidedefs.");
            }
            else
            {
                foreach(HashSet<Sector> component in Components(selected))
                {
                    int f, c; Bounds(component, out f, out c);
                    low = Math.Max(low, f + 1); high = Math.Min(high, c - 1);
                }
            }
            // Disjoint or closed height ranges still admit render-only
            // controls. Prefer the envelope of the selected sectors.
            if(high < low || (volume && high == low)) { low = min; high = max; }
            low = Math.Max(short.MinValue, low); high = Math.Min(short.MaxValue, high);
            if(high < low) { low = 0; high = 64; }
        }

        private static bool RepresentableHeight(int height)
        {
            return height >= short.MinValue && height <= short.MaxValue;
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
            Vector2D? fallback = null;
            List<Rectangle> virtualBoxes = new List<Rectangle>();
            foreach(Sector sector in General.Map.Map.Sectors)
                if(sector.HasVirtualFlat) virtualBoxes.Add(sector.VirtualFlatBounds);
            for(int attempt = 0; attempt <= 64; attempt++)
                for(int j = 0; j < choices.Length; j++)
                {
                    // Slide parallel to the map edge if a virtual outline
                    // occupies the preferred native donor position.
                    int offset = ((attempt + 1) / 2) * Size * (attempt % 2 == 0 ? 1 : -1);
                    Vector2D p = choices[j] + (j < 2 ? new Vector2D(0, offset) : new Vector2D(offset, 0));
                    double x0 = Math.Min(minx, p.x), x1 = Math.Max(maxx, p.x + width);
                    double y0 = Math.Min(miny, p.y), y1 = Math.Max(maxy, p.y + width);
                    if(p.x < General.Map.Config.LeftBoundary || p.x + width > General.Map.Config.RightBoundary ||
                        p.y < General.Map.Config.BottomBoundary || p.y + width > General.Map.Config.TopBoundary ||
                        x0 < -32640 || x1 > 32639 || y0 < -32752 || y1 > 32751 ||
                        x1 - x0 + 128 >= 32768 || y1 - y0 >= 32768) continue;
                    if(!fallback.HasValue) fallback = p;
                    RectangleF outline = new RectangleF(p.x, p.y, width, width);
                    if(!virtualBoxes.Exists(r => outline.IntersectsWith(r))) return p;
                }
            // Editor overlays may overlap native geometry. Never reject a
            // previously valid wall/volume control just because of one.
            if(fallback.HasValue) return fallback.Value;
            throw new InvalidOperationException("Not enough safe off-map space for another Surface Sector.");
        }
        internal static Rectangle FindVirtualFlatBounds(MapSet map)
        {
            // Use both actual and virtual geometry to keep newly created controls apart.
            // Indexed getters also work while the map's arrays are frozen during loading.
            int minx = short.MaxValue, miny = short.MaxValue, maxx = short.MinValue, maxy = short.MinValue;
            for(int i = 0; i < map.Vertices.Count; i++)
            {
                Vector2D p = map.GetVertexByIndex(i).Position;
                minx = Math.Min(minx, (int)Math.Floor(p.x)); maxx = Math.Max(maxx, (int)Math.Ceiling(p.x));
                miny = Math.Min(miny, (int)Math.Floor(p.y)); maxy = Math.Max(maxy, (int)Math.Ceiling(p.y));
            }
            List<Rectangle> occupied = new List<Rectangle>();
            for(int i = 0; i < map.Sectors.Count; i++)
            {
                Sector s = map.GetSectorByIndex(i);
                if(!s.HasVirtualFlat) continue;
                Rectangle r = s.VirtualFlatBounds; occupied.Add(r);
                minx = Math.Min(minx, r.Left); maxx = Math.Max(maxx, r.Right);
                miny = Math.Min(miny, r.Top); maxy = Math.Max(maxy, r.Bottom);
            }
            if(minx > maxx) minx = miny = maxx = maxy = 0;
            int left = (int)Math.Floor(minx / (double)Size) * Size;
            int right = (int)Math.Ceiling(maxx / (double)Size) * Size;
            int bottom = (int)Math.Floor(miny / (double)Size) * Size;
            int top = (int)Math.Ceiling(maxy / (double)Size) * Size;
            Rectangle[] choices = {
                new Rectangle(right + Size, top - Size, Size, Size),
                new Rectangle(left - 2 * Size, top - Size, Size, Size),
                new Rectangle(right - Size, top + Size, Size, Size),
                new Rectangle(right - Size, bottom - 2 * Size, Size, Size)
            };
            foreach(Rectangle r in choices)
                if(EnhancedMapData.ValidFlatBox(r.X, r.Y, r.Width, r.Height)) return r;

            // The map can fill the signed coordinate range. A virtual
            // control may overlap physical geometry without changing it.
            // Choose an unused display slot rather than refuse compilation.
            for(int y = short.MaxValue - Size; y >= short.MinValue; y -= Size)
                for(int x = short.MaxValue - Size; x >= short.MinValue; x -= Size)
                {
                    Rectangle box = new Rectangle(x, y, Size, Size);
                    if(!occupied.Exists(r => r.IntersectsWith(box))) return box;
                }
            throw new InvalidOperationException("No unused false-flat display position remains.");
        }

        private static void Capacity(int edges, bool pair, bool closed)
        {
            MapSet map = General.Map.Map;
            IMapSetIO io = General.Map.FormatInterface;
            Require(map.Vertices.Count + edges + (closed ? 0 : 1) <= io.MaxVertices &&
                map.Linedefs.Count + edges <= io.MaxLinedefs &&
                map.Sectors.Count + 1 <= Math.Min(io.MaxSectors, 32767) &&
                map.Sidedefs.Count + edges * (pair ? 2 : 1) <= io.MaxSidedefs,
                "The map is too close to the native geometry limits.");
        }
        private static string DonorTexture(string defaultTexture)
        {
            // Use the same drawing defaults as ordinary new sectors. The
            // untextured preference also applies to donor flats: BLANK is
            // the native invisible texture, not a missing-texture marker.
            return Tools.NoTexturesOnNewSectors || Blank(defaultTexture) ? "BLANK" : defaultTexture;
        }
        private static Sector NewSector(Sector template, int lo, int hi)
        {
            Sector result = General.Map.Map.CreateSector();
            Require(result != null, "Could not create Surface Sector.");
            template.CopyPropertiesTo(result);
            // New donor is a fresh control, not another named/flagged receptor.
            result.EnhancedLabel = "";
            result.EnhancedTopClipGridDensity = 0;
            result.EnhancedBottomClipGridDensity = 0;
            result.EnhancedBlindToMonsters = true;
            result.EnhancedNoFlats = false;
            result.ClearFlags();
            result.SetFlag("512", true); // Doom 64 sector Hide on Automap
            result.Tag = 0; result.Effect = 0;
            result.FloorHeight = lo; result.CeilHeight = hi;
            result.SetFloorTexture(DonorTexture(General.Settings.DefaultFloorTexture));
            result.SetCeilTexture(DonorTexture(General.Settings.DefaultCeilingTexture));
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
            // Keep the normal one-/two-sided flags. Donor lines are render
            // controls, not collision guides; use the Enhanced blockmap option
            // rather than consuming the legacy native flag.
            line.EnhancedNoBlockmap = true;
            line.EnhancedNoBsp = true;
            line.SetFlag(General.Map.Config.HideOnAutomapFlag, true);
            line.SetFlag("8388608", true); // Apply Wall Gradients (also for one-sided donors)
            return line;
        }
        private sealed class Controls
        {
            public Sector Primary;
            public readonly List<Linedef> Lines = new List<Linedef>();
        }

        // The control shape is only an editing handle. Keep the exact
        // requested edge count instead of rounding it up to a multiple of four.
        private static int ControlWidth(int edges)
        {
            return Math.Max(Size, ((edges + 3) / 4) * 8);
        }

        private static List<Vertex> ControlVertices(Vector2D p, int edges, bool closed)
        {
            int width = ControlWidth(edges);
            Vector2D[] corners = { p, p + new Vector2D(0, width),
                p + new Vector2D(width, width), p + new Vector2D(width, 0) };
            List<Vertex> vertices = new List<Vertex>();
            if(!closed || edges == 3)
            {
                // For one/two wall bands make a short open line/angle.
                // For three closed edges use a real, selectable triangle.
                int count = closed ? 3 : edges + 1;
                for(int i = 0; i < count; i++) vertices.Add(NewVertex(corners[i]));
                return vertices;
            }

            // Distribute the extra edges as evenly as possible around a
            // rectangle. At least eight map units per edge for large controls.
            for(int side = 0; side < 4; side++)
            {
                int segments = edges / 4 + (side < edges % 4 ? 1 : 0);
                for(int j = 0; j < segments; j++)
                {
                    int offset = j * width / segments;
                    Vector2D direction = (corners[(side + 1) % 4] - corners[side]) / width;
                    vertices.Add(NewVertex(corners[side] + direction * offset));
                }
            }
            return vertices;
        }

        // Closed cap donors remain ordinary selectable polygons in the
        // editor. Open wall-only controls keep their native sector references,
        // but both Enhanced flags keep them out of runtime BSP/BLOCKMAP.
        private static Controls MakeControls(Sector template, Vector2D p, int lo, int hi,
            int edges, bool paired, bool closed, IList<Sidedef> boundary, string texture)
        {
            Controls result = new Controls();
            Sector s = result.Primary = NewSector(template, lo, hi);
            List<Vertex> vertices = ControlVertices(p, edges, closed);
            for(int i = 0; i < edges; i++)
            {
                // Preserve receptor front -> donor front and back -> back.
                // Native one-sided boundaries need no donated wall, but
                // their matching edge keeps the cap donor outline closed.
                bool hasWall = boundary != null && i < boundary.Count && boundary[i].Other != null;
                bool blankFront = boundary != null && (!hasWall || boundary[i].IsFront);
                bool blankBack = boundary != null && (!hasWall || !blankFront);
                result.Lines.Add(NewLine(vertices[i], vertices[(i + 1) % vertices.Count],
                    s, paired ? s : null, texture, blankFront, blankBack));
            }
            return result;
        }

        // A lookup belongs to one read-only operation (for example a map
        // analysis run). Build each set lazily and never retain it after edits.
        public sealed class OpenWallControlCheck
        {
            private readonly MapSet map;
            private HashSet<Linedef> wallDonors;
            private HashSet<Sector> linkedSectors;

            public OpenWallControlCheck(MapSet map)
            {
                this.map = map;
            }

            // An open sector is intentional only if it consists exclusively
            // of live wall donors omitted from both BSP and BLOCKMAP.
            // Keep the existing cap-identity check as well.
            public bool Contains(Sector sector)
            {
                if(!Active || sector == null || sector.IsDisposed || sector.Map != map ||
                    sector.Sidedefs.Count == 0) return false;

                HashSet<Linedef> lines = new HashSet<Linedef>();
                Dictionary<Vertex, int> degrees = new Dictionary<Vertex, int>();
                foreach(Sidedef side in sector.Sidedefs)
                {
                    Linedef line = side.Line;
                    if(!line.EnhancedNoBsp || !line.EnhancedNoBlockmap || line.EnhancedIdentity.Length == 0 ||
                        line.Start == line.End) return false;
                    if(!lines.Add(line)) continue;
                    AddDegree(degrees, line.Start);
                    AddDegree(degrees, line.End);
                }
                bool open = false;
                foreach(int degree in degrees.Values) if(degree != 2) { open = true; break; }
                if(!open) return false;

                if(wallDonors == null)
                {
                    wallDonors = new HashSet<Linedef>();
                    foreach(EnhancedLink link in ResolveLinedefs(map))
                        if(link.Kind == EnhancedKind.Wall) wallDonors.Add((Linedef)link.Donor);
                }
                if(!wallDonors.IsSupersetOf(lines)) return false;

                if(sector.EnhancedIdentity.Length != 0)
                {
                    if(linkedSectors == null)
                    {
                        linkedSectors = new HashSet<Sector>();
                        foreach(EnhancedLink link in ResolveSectors(map))
                        {
                            linkedSectors.Add((Sector)link.Receptor);
                            linkedSectors.Add((Sector)link.Donor);
                        }
                    }
                    if(linkedSectors.Contains(sector)) return false;
                }
                return true;
            }

            private static void AddDegree(Dictionary<Vertex, int> degrees, Vertex vertex)
            {
                int degree;
                degrees.TryGetValue(vertex, out degree);
                degrees[vertex] = degree + 1;
            }
        }

        // Retain the single-sector entry point for callers not doing a batch.
        public static bool IsOpenWallControl(Sector sector)
        {
            return sector != null && new OpenWallControlCheck(sector.Map).Contains(sector);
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
            // Prefer an unused interval, but overlapping surfaces are valid.
            // If all of it is occupied, use the entire suggested range.
            if(length < (band ? 2 : 1)) { best = 0; length = occupied.Length; }
            if(length == 1) { low = high = min + best; return; }
            if(band)
            {
                low = min + best + (length - 1) / 3;
                high = Math.Max(low + 1, min + best + (length - 1) * 2 / 3);
            }
            else low = high = min + best + (length - 1) / 2;
        }

        private static void BlockWallLinks(bool[] occupied, int min, Linedef line, LinkIndex walls)
        {
            foreach(EnhancedLink link in walls.Get(line))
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
            SurfaceLookup lookup = new SurfaceLookup();
            SectorHeightRange(sectors, volume, lookup, out min, out max);
            bool[] occupied = new bool[max - min + 1];
            foreach(Sector sector in sectors)
                foreach(EnhancedLink link in lookup.Sectors.Get(sector))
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
                    BlockWallLinks(occupied, min, side.Line, lookup.Walls);
                    if(side.Other == null) continue;
                    foreach(EnhancedLink link in lookup.Sectors.Get(side.Other.Sector))
                        if(link.Receptor == side.Other.Sector && link.Kind == EnhancedKind.Volume)
                        {
                            Sector donor = (Sector)link.Donor;
                            Block(occupied, min, donor.FloorHeight, donor.CeilHeight);
                        }
                }
            DefaultRange(occupied, min, volume, out low, out high);
            return CreateValidatedSectorSurface(sectors, kind, low, high);
        }

        public static Linedef CreateWallSurface(ICollection<Linedef> lines)
        {
            int min, max, low, high;
            SurfaceLookup lookup = new SurfaceLookup();
            WallHeightRange(lines, lookup, out min, out max);
            bool[] occupied = new bool[max - min + 1];
            foreach(Linedef line in lines) BlockWallLinks(occupied, min, line, lookup.Walls);
            bool paired = false;
            foreach(Linedef line in lines) if(line.Back != null) { paired = true; break; }
            DefaultRange(occupied, min, true, out low, out high);
            return CreateValidatedWallSurface(lines, low, high, paired);
        }

        public static Sector CreateSectorSurface(ICollection<Sector> sectors, EnhancedKind kind, int low, int high)
        {
            Require(kind != EnhancedKind.Wall, "Use Linedefs Mode to create a wall surface.");
            bool volume = kind == EnhancedKind.Volume;
            int min, max; SectorHeightRange(sectors, volume, out min, out max);
            return CreateValidatedSectorSurface(sectors, kind, low, high);
        }

        // Selection has already been validated; no map edits have occurred.
        private static Sector CreateValidatedSectorSurface(ICollection<Sector> sectors, EnhancedKind kind, int low, int high)
        {
            Require(kind != EnhancedKind.Wall, "Use Linedefs Mode to create a wall surface.");
            bool volume = kind == EnhancedKind.Volume;
            Require(RepresentableHeight(low) && (!volume || RepresentableHeight(high)),
                "Choose surface heights within the signed 16-bit map format.");
            HashSet<Sector> selection = new HashSet<Sector>(sectors);
            List<Sidedef> boundary = Boundary(selection);
            Sector template = null;
            foreach(Sector sector in sectors)
                if(template == null) template = sector;
            // Count the entire exterior perimeter, not just the exposed
            // two-sided walls. A one-sided native wall does not get a wall
            // link, but its corresponding donor edge keeps the outline closed.
            // Only floating sectors need an actual closed donor outline.
            int edges = volume ? Math.Max(3, boundary.Count) : 0;
            Capacity(edges, volume, true);
            Vector2D position = volume ? ControlPosition(ControlWidth(edges)) : new Vector2D();
            Rectangle flatBox = volume ? Rectangle.Empty : FindVirtualFlatBounds(General.Map.Map);
            General.Settings.FindDefaultDrawSettings();
            string wallTexture = DonorTexture(General.Settings.DefaultTexture);
            Controls controls = null;
            int controlLow = kind == EnhancedKind.Ceiling ? Math.Max(short.MinValue, low - 8) : low;
            int controlHigh = volume ? high : kind == EnhancedKind.Ceiling ? low : Math.Min(short.MaxValue, low + 8);
            Commit(volume ? "Create floating sector" : "Create false flat", delegate
            {
                if(volume)
                    controls = MakeControls(template, position, controlLow, controlHigh, edges, true, true, boundary, wallTexture);
                else
                {
                    controls = new Controls();
                    controls.Primary = NewSector(template, controlLow, controlHigh);
                    controls.Primary.SetVirtualFlatBounds(flatBox);
                }
                foreach(Sector sector in sectors) sector.AddEnhancedReference(kind, controls.Primary);
                if(volume)
                    for(int i = 0; i < boundary.Count; i++)
                        if(boundary[i].Other != null)
                            boundary[i].Line.AddEnhancedReference(EnhancedKind.Wall, controls.Lines[i]);
            });
            return controls.Primary;
        }

        public static void WallHeightRange(ICollection<Linedef> lines, out int low, out int high)
        {
            WallHeightRange(lines, new SurfaceLookup(), out low, out high);
        }

        private static void WallHeightRange(ICollection<Linedef> lines, SurfaceLookup lookup, out int low, out int high)
        {
            Require(Active && lines.Count > 0, "Select at least one receptor linedef in Doom 64 Enhanced mode.");
            low = short.MinValue; high = short.MaxValue;
            int min = short.MaxValue, max = short.MinValue;
            foreach(Linedef line in lines)
            {
                Require(!line.IsDisposed && line.Front != null && !lookup.Walls.IsDonor(line),
                    "Select physical receptor linedefs, not Surface Linedefs.");
                Require(line.IsFlagSet(General.Map.Config.DoubleSidedFlag) == (line.Back != null),
                    "The two-sided flag does not match the receptor's actual sidedefs.");
                Sector front = line.Front.Sector, back = line.Back == null ? null : line.Back.Sector;
                int f = front.FloorHeight, c = front.CeilHeight;
                if(back != null)
                {
                    f = Math.Min(f, back.FloorHeight);
                    c = Math.Max(c, back.CeilHeight);
                }
                low = Math.Max(low, f); high = Math.Min(high, c);
                min = Math.Min(min, Math.Min(f, c)); max = Math.Max(max, Math.Max(f, c));
            }
            // Heights are only a suggested starting range. Each visible side
            // is clipped independently, and a completely invisible band is valid.
            if(high <= low) { low = min; high = max; }
            low = Math.Max(short.MinValue, low); high = Math.Min(short.MaxValue, high);
            if(high <= low) { low = 0; high = 64; }
        }
        public static Linedef CreateWallSurface(ICollection<Linedef> lines, int low, int high, bool twoSided)
        {
            int min, max; WallHeightRange(lines, out min, out max);
            return CreateValidatedWallSurface(lines, low, high, twoSided);
        }

        private static Linedef CreateValidatedWallSurface(ICollection<Linedef> lines, int low, int high, bool twoSided)
        {
            Require(RepresentableHeight(low) && RepresentableHeight(high),
                "Choose wall heights within the signed 16-bit map format.");
            Sector template = null;
            foreach(Linedef line in lines)
            {
                if(template == null) template = line.Front.Sector;
            }
            // Each selected receptor receives its own material donor.
            // Keep the shared height sector; explicit Link Existing Surface
            // remains available when the mapper wants to share a material.
            List<Linedef> receptors = new List<Linedef>(lines);
            bool closed = receptors.Count >= 3;
            Capacity(receptors.Count, twoSided, closed);
            Vector2D position = ControlPosition(ControlWidth(receptors.Count));
            General.Settings.FindDefaultDrawSettings();
            string texture = DonorTexture(General.Settings.DefaultTexture);
            Linedef result = null;
            Commit("Create wall surface", delegate
            {
                Controls controls = MakeControls(template, position, low, high, receptors.Count, twoSided, closed, null, texture);
                result = controls.Lines[0];
                for(int i = 0; i < receptors.Count; i++)
                    receptors[i].AddEnhancedReference(EnhancedKind.Wall, controls.Lines[i]);
            });
            return result;
        }
    }
}
