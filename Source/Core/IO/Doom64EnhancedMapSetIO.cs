using System;
using System.Collections.Generic;
using System.IO;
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
            Dictionary<string, byte[]> baked = new Dictionary<string, byte[]>();
            foreach(string name in EnhancedMapData.CheckedNames)
                baked.Add(name, ReadLump(file, name));
            return EnhancedMapData.Recover(metadata, baked);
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
            if(metadata != null)
            {
                if(EnhancedMapData.IsBaked(metadata))
                {
                    Dictionary<string, byte[]> restored = ReadRecovery(wad, metadata);
                    // The WAD here is the editor's isolated temporary map, not the user's file.
                    foreach(KeyValuePair<string, byte[]> pair in restored)
                        SetLump(pair.Key, pair.Value);
                    General.WriteLogLine("Restored editable ENHANCED geometry from BAKED 2.");
                }
                else EnhancedMapData.Parse(metadata);
            }
            return base.Read(map, mapname);
        }

        protected override void ReadEnhancedLinks(Dictionary<int, Sector> sectors, Dictionary<int, Linedef> lines)
        {
            byte[] metadata = ReadLump(wad, "ENHANCED");
            if(metadata == null) return;
            foreach(EnhancedRecord record in EnhancedMapData.Parse(metadata))
            {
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
                        r.Sidedefs.Count == 0 || d.Sidedefs.Count == 0)
                        throw new InvalidDataException("ENHANCED: a referenced source sector is missing or unused.");
                    receptor = r; donor = d;
                }
                receptor.AddEnhancedReference(record.Kind, donor);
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
            byte[] metadata = EnhancedMapData.Encode(records);
            // Validate before writing any geometry, including duplicate/self references.
            if(metadata != null) EnhancedMapData.Parse(metadata);
            base.Write(map, mapname, position);
            SetLump("ENHANCED", metadata);
            // Never retain stale generated nodes beside restored, newly written source geometry.
            foreach(string name in new string[] { "SEGS", "SSECTORS", "LEAFS", "NODES", "BLOCKMAP", "REJECT" })
                SetLump(name, null);
        }
    }
}
