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
        private static List<EnhancedLink> Resolve<T>(ICollection<T> elements) where T : MapElement
        {
            Dictionary<string, T> donors = new Dictionary<string, T>();
            List<EnhancedLink> result = new List<EnhancedLink>();
            foreach(T element in elements)
                if(!element.IsDisposed && element.EnhancedIdentity.Length != 0)
                    donors[element.EnhancedIdentity] = element;
            foreach(T element in elements)
                if(!element.IsDisposed)
                    foreach(EnhancedReference reference in element.EnhancedReferences)
                    {
                        T donor;
                        if(donors.TryGetValue(reference.Donor, out donor))
                            result.Add(new EnhancedLink(element, donor, reference));
                    }
            return result;
        }
        public static List<EnhancedLink> GetLinks(MapElement element)
        {
            List<EnhancedLink> result = new List<EnhancedLink>();
            if(!Active || element == null || element.IsDisposed) return result;
            List<EnhancedLink> links = element is Sector ? Resolve(General.Map.Map.Sectors) :
                Resolve(General.Map.Map.Linedefs);
            foreach(EnhancedLink link in links)
                if(link.Receptor == element || link.Donor == element) result.Add(link);
            return result;
        }
        public static void RemoveLinks(ICollection<EnhancedLink> links)
        {
            Require(Active, "Select Doom 64 Enhanced first.");
            if(links.Count == 0) return;
            General.Map.UndoRedo.CreateUndo("Remove surface links");
            foreach(EnhancedLink link in links)
                if(!link.Receptor.IsDisposed) link.Receptor.RemoveEnhancedReference(link.Reference);
            General.Map.IsChanged = true;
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
            List<EnhancedLink> walls = Resolve(General.Map.Map.Linedefs);
            foreach(Sector sector in selected)
                Require(!sector.IsDisposed && sector.Sidedefs.Count > 0 && !IsSurfaceDonor(sector) &&
                    !IsWallControl(sector, walls), "Select physical receptor sectors, not Surface Sectors or wall controls.");
            return selected;
        }

        // Inclusive range for the plane height or volume bottom/top. The native
        // builder's current full-depth dry-rim and equal-room-height rules
        // are checked before placing controls.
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
                        Require(side.Other != null && !HasPlane(side.Other.Sector),
                            "Select the entire connected pool, surrounded by two-sided dry-rim sectors.");
                        Require(side.Sector.FloorHeight == f && side.Sector.CeilHeight == c &&
                            side.Other.Sector.CeilHeight >= c,
                            "The current compiler needs full-depth outer pool walls; internal platforms may vary.");
                        foreach(EnhancedLink link in GetLinks(side.Sector))
                            Require(link.Receptor != side.Sector || link.Kind != EnhancedKind.Volume,
                                "Select the surrounding physical sectors as well as floating-sector receptors.");
                        high = Math.Min(high, side.Other.Sector.FloorHeight);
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
            Vector2D[] choices = { new Vector2D(right + Size, top - Size), new Vector2D(left - Size - width, top - Size),
                new Vector2D(right - width, top + Size), new Vector2D(right - width, bottom - 2 * Size) };
            foreach(Vector2D p in choices)
            {
                double x0 = Math.Min(minx, p.x), x1 = Math.Max(maxx, p.x + width);
                double y0 = Math.Min(miny, p.y), y1 = Math.Max(maxy, p.y + Size);
                if(p.x >= General.Map.Config.LeftBoundary && p.x + width <= General.Map.Config.RightBoundary &&
                    p.y >= General.Map.Config.BottomBoundary && p.y + Size <= General.Map.Config.TopBoundary &&
                    x0 >= -32640 && x1 <= 32639 && y0 >= -32752 && y1 <= 32751 &&
                    x1 - x0 + 128 < 32768 && y1 - y0 < 32768) return p;
            }
            throw new InvalidOperationException("Not enough safe off-map space for another Surface Sector.");
        }
        private static void Capacity(bool pair)
        {
            MapSet map = General.Map.Map;
            IMapSetIO io = General.Map.FormatInterface;
            Require(map.Vertices.Count + (pair ? 6 : 4) <= io.MaxVertices &&
                map.Linedefs.Count + (pair ? 7 : 4) <= io.MaxLinedefs &&
                map.Sectors.Count + (pair ? 2 : 1) <= Math.Min(io.MaxSectors, 32767) &&
                map.Sidedefs.Count + (pair ? 8 : 4) <= io.MaxSidedefs,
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
        private static void SetStyle(Sidedef side, string texture, bool blank, bool paired)
        {
            // Lower/upper textures are also edited normally in the linedef
            // dialog. The middle texture lets one-sided controls be visible.
            string t = blank ? "BLANK" : texture;
            side.Update(0, 0, "BLANK", paired ? "-" : t, t);
        }
        private static Linedef NewLine(Vertex a, Vertex b, Sector front, Sector back, string texture, bool blankFront, bool blankBack)
        {
            MapSet map = General.Map.Map;
            Linedef line = map.CreateLinedef(a, b);
            Require(line != null, "Could not create Surface Linedef.");
            Sidedef sd = map.CreateSidedef(line, true, front);
            Require(sd != null, "Could not create front Surface Sidedef.");
            SetStyle(sd, texture, blankFront, back != null);
            if(back != null)
            {
                sd = map.CreateSidedef(line, false, back);
                Require(sd != null, "Could not create back Surface Sidedef.");
                SetStyle(sd, texture, blankBack, true);
            }
            line.ApplySidedFlags();
            // A two-sided control boundary must not be a physical blocking wall.
            if(back != null) line.SetFlag("8388608", true); // Apply Wall Gradients
            return line;
        }
        private sealed class Controls
        {
            public Sector Primary;
            public Linedef FrontOnly, PairLine;
        }
        // Same clockwise rectangle / adjacent two-rectangle pattern as the
        // Stage 6/7 native tests. A paired line's front belongs to Primary.
        private static Controls MakeControls(Sector template, Vector2D p, int lo, int hi, bool pair,
            bool blankFront, bool blankBack, string texture)
        {
            Controls result = new Controls();
            Sector s = result.Primary = NewSector(template, lo, hi);
            Vertex a = NewVertex(p), b = NewVertex(p + new Vector2D(0, Size)),
                c = NewVertex(p + new Vector2D(Size, Size)), d = NewVertex(p + new Vector2D(Size, 0));
            result.FrontOnly = NewLine(a, b, s, null, texture, false, true);
            NewLine(b, c, s, null, texture, false, true);
            NewLine(d, a, s, null, texture, false, true);
            if(!pair) NewLine(c, d, s, null, texture, false, true);
            else
            {
                Sector other = NewSector(template, lo, hi);
                Vertex e = NewVertex(p + new Vector2D(2 * Size, Size)), f = NewVertex(p + new Vector2D(2 * Size, 0));
                NewLine(c, e, other, null, texture, false, true);
                NewLine(e, f, other, null, texture, false, true);
                NewLine(f, d, other, null, texture, false, true);
                result.PairLine = NewLine(c, d, s, other, texture, blankFront, blankBack);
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

        public static Sector CreateSectorSurface(ICollection<Sector> sectors, EnhancedKind kind, int low, int high, bool twoSided)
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
            // The cap sector alone supplies the two flat textures. A shared
            // wall control is sufficient for all edges with the same orientation.
            bool backExterior = false;
            if(volume)
                foreach(Sidedef side in boundary) if(side.IsFront) backExterior = true;
            bool pair = volume && (twoSided || backExterior);
            Capacity(pair); Vector2D position = ControlPosition(pair ? Size * 2 : Size);
            string wallTexture = Texture(General.Settings.DefaultTexture, template.FloorTexture);
            Controls controls = null;
            int controlLow = kind == EnhancedKind.Ceiling ? Math.Max(short.MinValue, low - 8) : low;
            int controlHigh = volume ? high : kind == EnhancedKind.Ceiling ? low : Math.Min(short.MaxValue, low + 8);
            Commit(volume ? "Create floating sector" : "Create false surface", delegate
            {
                controls = MakeControls(template, position, controlLow, controlHigh, pair,
                    !twoSided && backExterior, false, wallTexture);
                foreach(Sector sector in sectors) sector.AddEnhancedReference(kind, controls.Primary);
                if(volume)
                    foreach(Sidedef side in boundary)
                    {
                        Linedef donor = twoSided || side.IsFront ? controls.PairLine : controls.FrontOnly;
                        side.Line.AddEnhancedReference(EnhancedKind.Wall, donor);
                    }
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
                // pool/volume wall links can still be edited and unlinked.
                Require(!HasPlane(front) && !HasPlane(back),
                    "Create Wall Surface currently supports standalone bands. Edit existing pool wall donors directly.");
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
            Capacity(twoSided); Vector2D position = ControlPosition(twoSided ? Size * 2 : Size);
            string texture = Texture(General.Settings.DefaultTexture, template.FloorTexture);
            Linedef result = null;
            Commit("Create wall surface", delegate
            {
                Controls controls = MakeControls(template, position, low, high, twoSided, false, false, texture);
                result = twoSided ? controls.PairLine : controls.FrontOnly;
                foreach(Linedef line in lines) line.AddEnhancedReference(EnhancedKind.Wall, result);
            });
            return result;
        }
    }
}
