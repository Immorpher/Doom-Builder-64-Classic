using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using CodeImp.DoomBuilder.Map;

namespace CodeImp.DoomBuilder.IO
{
    // The editable geometry is always native Doom 64 geometry, never the baked helpers.
    internal sealed class Doom64EnhancedMapSetIO : Doom64MapSetIO
    {
        public Doom64EnhancedMapSetIO(WAD wad, MapManager manager) : base(wad, manager) { }

        protected override bool SupportsEnhanced { get { return true; } }

        internal static byte[] ReadLump(WAD file, string name)
        {
            Lump lump = file.FindLump(name);
            return lump == null ? null : lump.Stream.ReadAllBytes();
        }

        internal static Dictionary<string, byte[]> ReadRecovery(WAD file, byte[] metadata)
        {
            List<EnhancedRecord> records;
            return ReadRecovery(file, metadata, out records);
        }

        private static Dictionary<string, byte[]> ReadRecovery(WAD file, byte[] metadata,
            out List<EnhancedRecord> records)
        {
            Dictionary<string, byte[]> baked = new Dictionary<string, byte[]>();
            foreach(string name in EnhancedMapData.CheckedNames)
                baked.Add(name, ReadLump(file, name));
            return EnhancedMapData.Recover(metadata, baked, out records);
        }

        private void SetLump(string name, byte[] bytes)
        {
            int index = wad.FindLumpIndex(name);
            if(index >= 0) wad.RemoveAt(index);
            else index = wad.Lumps.Count;
            if(bytes == null) return;
            Lump lump = wad.Insert(name, index, bytes.Length);
            lump.Stream.Write(bytes, 0, bytes.Length);
        }

        public override MapSet Read(MapSet map, string mapname)
        {
            byte[] metadata = ReadLump(wad, "ENHANCED");
            List<EnhancedRecord> records = null;
            if(metadata != null)
            {
                if(EnhancedMapData.IsBaked(metadata))
                {
                    Dictionary<string, byte[]> restored = ReadRecovery(wad, metadata, out records);
                    // The WAD here is the editor's isolated temporary map, not the user's file.
                    using(wad.DeferDirectoryWrites())
                    {
                        foreach(KeyValuePair<string, byte[]> pair in restored)
                            SetLump(pair.Key, pair.Value);
                    }
                    General.WriteLogLine("Restored editable ENHANCED geometry from BAKED 2.");
                }
                else records = EnhancedMapData.Parse(metadata);
            }
            return ReadNativeMap(map, mapname, records);
        }

        protected override void ReadEnhancedLinks(IList<EnhancedRecord> records, Dictionary<int, Sector> sectors,
            Dictionary<int, Linedef> lines, Dictionary<int, Thing> things)
        {
            // Restore the editor controls before resolving any surface links.
            foreach(EnhancedRecord record in records)
            {
                if(record.Kind != EnhancedKind.FlatBox) continue;
                Sector sector;
                if(!sectors.TryGetValue(record.Receptor, out sector) || sector.Sidedefs.Count != 0)
                    throw new InvalidDataException("ENHANCED: a false-flat box must name a sector without sidedefs.");
                sector.SetVirtualFlatBounds(new Rectangle(record.X, record.Y, record.Width, record.Height));
            }
            // Legacy sector-only experimental maps lacked display metadata.
            // Permit them only as flat donors, never as receptors or volumes.
            foreach(EnhancedRecord record in records)
            {
                if(record.Kind != EnhancedKind.Floor && record.Kind != EnhancedKind.Ceiling) continue;
                Sector donor;
                if(sectors.TryGetValue(record.Donor, out donor) && donor.Sidedefs.Count == 0 && !donor.HasVirtualFlat)
                    donor.SetVirtualFlatBounds(EnhancedSurfaceEditor.FindVirtualFlatBounds(donor.Map));
            }
            // Relationships first, so a missing legacy density can default to the
            // old 8-unit grid. Explicit clip records (including zero) win.
            foreach(EnhancedRecord record in records)
            {
                if(!EnhancedMapData.IsRelationship(record.Kind)) continue;
                MapElement receptor, donor;
                if(record.Kind == EnhancedKind.Wall)
                {
                    Linedef r, d;
                    if(!lines.TryGetValue(record.Receptor, out r) || !lines.TryGetValue(record.Donor, out d))
                        throw new InvalidDataException("ENHANCED: a referenced source linedef is missing or invalid.");
                    receptor = r; donor = d;
                }
                else
                {
                    Sector r, d;
                    if(!sectors.TryGetValue(record.Receptor, out r) || !sectors.TryGetValue(record.Donor, out d) ||
                        r.Sidedefs.Count == 0 || r.HasVirtualFlat ||
                        (d.Sidedefs.Count == 0 && (!d.HasVirtualFlat || record.Kind == EnhancedKind.Volume)))
                        throw new InvalidDataException("ENHANCED: a referenced source sector is missing or unused.");
                    receptor = r; donor = d;
                }
                receptor.AddEnhancedReference(record.Kind, donor);
                if(donor is Sector)
                {
                    donor.EnhancedTopClipGridDensity = 5;
                    donor.EnhancedBottomClipGridDensity = 5;
                }
            }
            foreach(EnhancedRecord record in records)
            {
                if(EnhancedMapData.IsRelationship(record.Kind)) continue;
                int index = record.Receptor;
                Sector sector; Linedef line; Thing thing;
                switch(record.Kind)
                {
                    case EnhancedKind.Clip:
                    case EnhancedKind.Blind:
                    case EnhancedKind.NoFlats:
                    case EnhancedKind.SectorLabel:
                        if(!sectors.TryGetValue(index, out sector))
                            throw new InvalidDataException("ENHANCED: sector metadata refers to a missing sector.");
                        if(record.Kind == EnhancedKind.Clip)
                        {
                            sector.EnhancedTopClipGridDensity = record.Donor;
                            sector.EnhancedBottomClipGridDensity = record.BottomDensity;
                        }
                        else if(record.Kind == EnhancedKind.Blind) sector.EnhancedBlindToMonsters = true;
                        else if(record.Kind == EnhancedKind.NoFlats) sector.EnhancedNoFlats = true;
                        else sector.EnhancedLabel = record.Label;
                        break;
                    case EnhancedKind.NoBlockmap:
                    case EnhancedKind.MergeSides:
                    case EnhancedKind.NoBsp:
                    case EnhancedKind.LineLabel:
                        if(!lines.TryGetValue(index, out line))
                            throw new InvalidDataException("ENHANCED: linedef metadata refers to a missing linedef.");
                        if(record.Kind == EnhancedKind.NoBlockmap) line.EnhancedNoBlockmap = true;
                        else if(record.Kind == EnhancedKind.MergeSides) line.EnhancedMergeSides = true;
                        else if(record.Kind == EnhancedKind.NoBsp) line.EnhancedNoBsp = true;
                        else line.EnhancedLabel = record.Label;
                        break;
                    case EnhancedKind.ThingLabel:
                        if(!things.TryGetValue(index, out thing))
                            throw new InvalidDataException("ENHANCED: thing label refers to a missing thing.");
                        thing.EnhancedLabel = record.Label;
                        break;
                }
            }
        }

        private static void Collect<T>(ICollection<T> elements, List<EnhancedRecord> records) where T : MapElement
        {
            Dictionary<string, int> indices = new Dictionary<string, int>();
            int index = 0;
            foreach(T element in elements)
            {
                if(element.EnhancedIdentity.Length != 0)
                {
                    if(indices.ContainsKey(element.EnhancedIdentity))
                        throw new InvalidDataException("ENHANCED: duplicate editor element identity.");
                    indices.Add(element.EnhancedIdentity, index);
                }
                index++;
            }
            index = 0;
            foreach(T element in elements)
            {
                if(!element.HasEnhancedReferences)
                {
                    index++;
                    continue;
                }
                foreach(EnhancedReference reference in element.EnhancedReferences)
                {
                    int donor;
                    // Deleted surface controls must never silently retarget to a new record.
                    // Keep the reference in the live editor for undo, but omit it on disk.
                    if(indices.TryGetValue(reference.Donor, out donor))
                        records.Add(new EnhancedRecord(reference.Kind, index, donor));
                    else General.ErrorLogger.Add(ErrorType.Warning, "ENHANCED: a relationship to a deleted surface was omitted.");
                }
                index++;
            }
        }

        public override void Write(MapSet map, string mapname, int position)
        {
            List<EnhancedRecord> records = new List<EnhancedRecord>();
            Collect(map.Sectors, records);
            Collect(map.Linedefs, records);
            HashSet<int> donors = new HashSet<int>();
            foreach(EnhancedRecord record in records)
                if(record.Kind != EnhancedKind.Wall) donors.Add(record.Donor);
            // The enumerations below are in exactly the same order as native IO.
            int index = 0;
            foreach(Sector sector in map.Sectors)
            {
                if(donors.Contains(index) || sector.EnhancedTopClipGridDensity != 0 || sector.EnhancedBottomClipGridDensity != 0)
                    records.Add(new EnhancedRecord(EnhancedKind.Clip, index, sector.EnhancedTopClipGridDensity, null, sector.EnhancedBottomClipGridDensity));
                if(sector.EnhancedBlindToMonsters)
                    records.Add(new EnhancedRecord(EnhancedKind.Blind, index, 0));
                if(sector.EnhancedNoFlats) records.Add(new EnhancedRecord(EnhancedKind.NoFlats, index, 0));
                if(sector.EnhancedLabel.Length != 0)
                    records.Add(new EnhancedRecord(EnhancedKind.SectorLabel, index, 0, sector.EnhancedLabel));
                if(sector.HasVirtualFlat)
                {
                    if(sector.Sidedefs.Count != 0)
                        throw new InvalidDataException("ENHANCED: virtual flat donor has sidedefs.");
                    Rectangle r = sector.VirtualFlatBounds;
                    records.Add(new EnhancedRecord(EnhancedKind.FlatBox, index, 0, null, -1, r.X, r.Y, r.Width, r.Height));
                }
                index++;
            }
            index = 0;
            foreach(Linedef line in map.Linedefs)
            {
                if(line.EnhancedNoBlockmap) records.Add(new EnhancedRecord(EnhancedKind.NoBlockmap, index, 0));
                if(line.EnhancedMergeSides) records.Add(new EnhancedRecord(EnhancedKind.MergeSides, index, 0));
                if(line.EnhancedNoBsp) records.Add(new EnhancedRecord(EnhancedKind.NoBsp, index, 0));
                if(line.EnhancedLabel.Length != 0)
                    records.Add(new EnhancedRecord(EnhancedKind.LineLabel, index, 0, line.EnhancedLabel));
                index++;
            }
            index = 0;
            foreach(Thing thing in map.Things)
            {
                if(thing.EnhancedLabel.Length != 0)
                    records.Add(new EnhancedRecord(EnhancedKind.ThingLabel, index, 0, thing.EnhancedLabel));
                index++;
            }
            foreach(EnhancedRecord record in records)
            {
                if(!EnhancedMapData.IsRelationship(record.Kind) || record.Kind == EnhancedKind.Wall) continue;
                Sector receptor = map.GetSectorByIndex(record.Receptor), donor = map.GetSectorByIndex(record.Donor);
                if(receptor.HasVirtualFlat || (donor.HasVirtualFlat && record.Kind == EnhancedKind.Volume))
                    throw new InvalidDataException("ENHANCED: virtual sectors are false-flat donors only.");
            }
            // Encode validates the typed records before any geometry is written.
            byte[] metadata = EnhancedMapData.Encode(records);
            using(wad.DeferDirectoryWrites())
            {
                base.Write(map, mapname, position);
                SetLump("ENHANCED", metadata);
                // Never retain stale generated nodes beside restored, newly written source geometry.
                foreach(string name in new string[] { "SEGS", "SSECTORS", "LEAFS", "NODES", "BLOCKMAP", "REJECT" })
                    SetLump(name, null);
            }
        }
    }
}
