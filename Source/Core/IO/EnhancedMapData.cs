// ENHANCED FS2 authoring and BAKED 2 recovery (BSP64 Enhanced Stage 7).
// The recovery codec deliberately has no editor or graphics dependencies.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace CodeImp.DoomBuilder.IO
{
    public enum EnhancedKind { Floor, Ceiling, Volume, Wall, Clip, Blind, NoBlockmap, MergeSides, SectorLabel, LineLabel, ThingLabel, NoFlats, NoBsp, FlatBox }

    internal sealed class EnhancedRecord
    {
        internal readonly EnhancedKind Kind;
        internal readonly int Receptor, Donor;
        internal readonly int BottomDensity;
        internal readonly string Label;
        internal readonly int X, Y, Width, Height;
        internal EnhancedRecord(EnhancedKind kind, int receptor, int donor, string label = null, int bottomDensity = -1,
            int x = 0, int y = 0, int width = 0, int height = 0)
        {
            Kind = kind; Receptor = receptor; Donor = donor; Label = label;
            X = x; Y = y; Width = width; Height = height;
            BottomDensity = kind == EnhancedKind.Clip && bottomDensity == -1 ? donor : bottomDensity;
        }
    }

    // Stored on the authored receptor; donor identity is independent of map indices.
    internal sealed class EnhancedReference
    {
        internal readonly EnhancedKind Kind;
        internal readonly string Donor;
        internal EnhancedReference(EnhancedKind kind, string donor)
        {
            Kind = kind; Donor = donor;
        }
    }

    internal static class EnhancedMapData
    {
        internal static readonly string[] CheckedNames = {
            "VERTEXES", "LINEDEFS", "SIDEDEFS", "SECTORS", "SEGS",
            "SSECTORS", "LEAFS", "NODES", "BLOCKMAP", "REJECT", "LIGHTS"
        };
        private const uint Absent = uint.MaxValue;
        private const int FixedSize = 164;
        private static readonly byte[] BakedPrefix = Encoding.ASCII.GetBytes("BAKED 2\n");

        private static void Require(bool condition, string message)
        {
            if(!condition) throw new InvalidDataException("ENHANCED: " + message);
        }

        internal static bool IsBaked(byte[] data)
        {
            if(data == null || data.Length < BakedPrefix.Length) return false;
            for(int i = 0; i < BakedPrefix.Length; i++)
                if(data[i] != BakedPrefix[i]) return false;
            return true;
        }

        private static uint ReadUInt(byte[] data, int offset)
        {
            return (uint)data[offset] | ((uint)data[offset + 1] << 8) |
                ((uint)data[offset + 2] << 16) | ((uint)data[offset + 3] << 24);
        }

        private static uint[] MakeCrcTable()
        {
            uint[] table = new uint[256];
            for(uint i = 0; i < 256; i++)
            {
                uint c = i;
                for(int j = 0; j < 8; j++)
                    c = (c >> 1) ^ ((c & 1) != 0 ? 0xedb88320u : 0u);
                table[i] = c;
            }
            return table;
        }
        private static readonly uint[] CrcTable = MakeCrcTable();

        private static uint Crc(byte[] data, int start)
        {
            uint c = uint.MaxValue;
            for(int i = start; i < data.Length; i++)
                c = (c >> 8) ^ CrcTable[(c ^ data[i]) & 255u];
            return c ^ uint.MaxValue;
        }

        // Validate every checked baked lump before restoring anything. Missing
        // source lumps are represented by null; LIGHTS is checked but unchanged.
        internal static Dictionary<string, byte[]> Recover(byte[] data, IDictionary<string, byte[]> baked)
        {
            List<EnhancedRecord> records;
            return Recover(data, baked, out records);
        }

        // A map being opened also needs the validated authoring records. Return
        // them from recovery instead of reading and parsing the metadata again.
        internal static Dictionary<string, byte[]> Recover(byte[] data, IDictionary<string, byte[]> baked,
            out List<EnhancedRecord> records)
        {
            Require(IsBaked(data) && data.Length >= FixedSize, "unsupported or truncated BAKED 2 envelope.");
            Require(ReadUInt(data, 8) == Crc(data, 12), "recovery checksum mismatch.");
            uint authorLength = ReadUInt(data, 12);
            uint anchors = ReadUInt(data, 16);
            Require(authorLength > 0 && anchors <= 32768, "invalid recovery counts.");
            uint[] lengths = new uint[CheckedNames.Length];
            for(int i = 0; i < CheckedNames.Length; i++)
            {
                uint length = ReadUInt(data, 36 + i * 8);
                uint crc = ReadUInt(data, 40 + i * 8);
                byte[] current;
                baked.TryGetValue(CheckedNames[i], out current);
                Require(current == null ? length == Absent :
                    length == (uint)current.Length && crc == Crc(current, 0),
                    "baked " + CheckedNames[i] + " was modified; refusing to discard edits.");
                lengths[i] = length;
            }
            int position = FixedSize;
            Require(authorLength <= (uint)(data.Length - position), "invalid authoring payload length.");
            byte[] author = new byte[(int)authorLength];
            Buffer.BlockCopy(data, position, author, 0, author.Length);
            position += author.Length;
            Dictionary<string, byte[]> result = new Dictionary<string, byte[]>();
            for(int i = 0; i < CheckedNames.Length - 1; i++)
            {
                uint length = ReadUInt(data, 124 + i * 4);
                byte[] original = null;
                if(length != Absent)
                {
                    Require(length <= (uint)(data.Length - position), "truncated original " + CheckedNames[i] + ".");
                    original = new byte[(int)length];
                    Buffer.BlockCopy(data, position, original, 0, original.Length);
                    position += original.Length;
                }
                result.Add(CheckedNames[i], original);
            }
            Require((long)anchors * 8 == data.Length - position, "invalid anchor manifest length.");
            uint[] sizes = { 8, 16, 12, 24 };
            for(int i = 0; i < sizes.Length; i++)
                Require(lengths[i] != Absent && lengths[i] % sizes[i] == 0 &&
                    ReadUInt(data, 20 + i * 4) <= lengths[i] / sizes[i],
                    "invalid pre-overlay geometry counts.");
            for(int i = 0; i < (int)anchors; i++, position += 8)
                Require(ReadUInt(data, position) >= ReadUInt(data, 24) &&
                    ReadUInt(data, position) < lengths[1] / 16 &&
                    ReadUInt(data, position + 4) < lengths[3] / 24, "invalid anchor index.");
            Require(result["VERTEXES"] != null && result["VERTEXES"].Length % 8 == 0 &&
                result["LINEDEFS"] != null && result["LINEDEFS"].Length % 16 == 0 &&
                result["SIDEDEFS"] != null && result["SIDEDEFS"].Length % 12 == 0 &&
                result["SECTORS"] != null && result["SECTORS"].Length % 24 == 0,
                "invalid original geometry lengths.");
            records = Parse(author);
            result.Add("ENHANCED", author);
            return result;
        }

        // Explorer views index editable sectors and lines, not render helpers.
        // BLOCKMAP is generated before ENHANCED baking; the original indices
        // are retained as the prefix of the final linedef array. REJECT is
        // expanded to the final sector count and therefore needs a new stride.
        internal static Dictionary<string, byte[]> ProjectExplorerTables(byte[] metadata,
            IDictionary<string, byte[]> baked, IDictionary<string, byte[]> authoring)
        {
            Dictionary<string, byte[]> source = Recover(metadata, baked);
            foreach(string name in new string[] { "VERTEXES", "LINEDEFS", "SIDEDEFS", "SECTORS", "ENHANCED" })
            {
                byte[] expected, actual = source[name];
                Require(authoring.TryGetValue(name, out expected) && expected != null &&
                    actual != null && expected.Length == actual.Length, "explorer source " + name + " mismatch.");
                for(int i = 0; i < actual.Length; i++)
                    if(expected[i] != actual[i]) throw new InvalidDataException("ENHANCED: explorer source " + name + " mismatch.");
            }

            int originalLines = source["LINEDEFS"].Length / 16;
            int compiledLines = (int)ReadUInt(metadata, 24);
            int originalSectors = source["SECTORS"].Length / 24;
            int compiledSectors = baked["SECTORS"].Length / 24;
            Require(ReadUInt(metadata, 32) == (uint)originalSectors,
                "explorer cannot map changed sector indices.");
            Dictionary<string, byte[]> result = new Dictionary<string, byte[]>();
            foreach(string name in new string[] { "VERTEXES", "LINEDEFS", "SIDEDEFS", "SECTORS" })
                result.Add(name, source[name]);

            // Retain the existing Blockmap Mode count check if the normal
            // builder pruned a degenerate linedef before ENHANCED baking.
            if(compiledLines != originalLines)
            {
                byte[] prefix = new byte[compiledLines * 16];
                Buffer.BlockCopy(baked["LINEDEFS"], 0, prefix, 0, prefix.Length);
                result["LINEDEFS"] = prefix;
            }
            byte[] blockmap;
            if(baked.TryGetValue("BLOCKMAP", out blockmap) && blockmap != null)
                result.Add("BLOCKMAP", blockmap);

            byte[] reject;
            if(baked.TryGetValue("REJECT", out reject) && reject != null)
                result.Add("REJECT", ProjectReject(reject, originalSectors, compiledSectors));
            return result;
        }

        // REJECT rows are bit-packed without padding between rows. Copy whole
        // bytes whenever possible, preserving both directions of each pair.
        internal static byte[] ProjectReject(byte[] reject, int originalSectors, int compiledSectors)
        {
            Require(originalSectors >= 0 && originalSectors <= compiledSectors,
                "explorer cannot map changed sector indices.");
            Require(reject.Length == ((long)compiledSectors * compiledSectors + 7) / 8,
                "explorer has an invalid baked REJECT table.");
            long bitCount = (long)originalSectors * originalSectors;
            byte[] projected = new byte[(int)((bitCount + 7) / 8)];
            if(originalSectors == compiledSectors)
            {
                Buffer.BlockCopy(reject, 0, projected, 0, projected.Length);
                int tail = (int)(bitCount & 7);
                if(tail != 0) projected[projected.Length - 1] &= (byte)((1 << tail) - 1);
                return projected;
            }

            for(int row = 0; row < originalSectors; row++)
            {
                long from = (long)row * compiledSectors;
                long to = (long)row * originalSectors;
                int remaining = originalSectors;
                int destShift = (int)(to & 7);
                // First finish the partial destination byte from the previous row.
                if(destShift != 0)
                {
                    int n = Math.Min(remaining, 8 - destShift);
                    projected[(int)(to >> 3)] |= (byte)(ReadRejectBits(reject, from, n) << destShift);
                    from += n; to += n; remaining -= n;
                }

                int full = remaining >> 3;
                if(full > 0)
                {
                    int src = (int)(from >> 3), dst = (int)(to >> 3);
                    int shift = (int)(from & 7);
                    if(shift == 0)
                        Buffer.BlockCopy(reject, src, projected, dst, full);
                    else
                        for(int i = 0; i < full; i++)
                            projected[dst + i] = (byte)(((reject[src + i] >> shift) |
                                (reject[src + i + 1] << (8 - shift))) & 255);
                    int copied = full * 8;
                    from += copied; to += copied; remaining -= copied;
                }

                if(remaining > 0)
                    projected[(int)(to >> 3)] |= (byte)ReadRejectBits(reject, from, remaining);
            }
            return projected;
        }

        private static int ReadRejectBits(byte[] source, long offset, int bits)
        {
            int index = (int)(offset >> 3), shift = (int)(offset & 7);
            int value = source[index] >> shift;
            if(shift + bits > 8)
                value |= source[index + 1] << (8 - shift);
            return value & ((1 << bits) - 1);
        }

        // Hex-encoded UTF-8 keeps labels unambiguous even with spaces, quotes,
        // comment characters, and non-ASCII text in the ASCII FS2 stream.
        private static readonly Encoding LabelEncoding = new UTF8Encoding(false, true);
        internal static string EncodeLabel(string label)
        {
            return BitConverter.ToString(LabelEncoding.GetBytes(label)).Replace("-", "").ToLowerInvariant();
        }

        internal static string DecodeLabel(string hex)
        {
            Require(hex.Length > 0 && hex.Length % 2 == 0, "invalid label encoding.");
            byte[] data = new byte[hex.Length / 2];
            for(int i = 0; i < data.Length; i++)
                Require(byte.TryParse(hex.Substring(i * 2, 2), NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out data[i]), "invalid label encoding.");
            try { return LabelEncoding.GetString(data); }
            catch(DecoderFallbackException) { throw new InvalidDataException("ENHANCED: invalid UTF-8 label."); }
        }

        internal static bool IsRelationship(EnhancedKind kind)
        {
            return kind == EnhancedKind.Floor || kind == EnhancedKind.Ceiling ||
                kind == EnhancedKind.Volume || kind == EnhancedKind.Wall;
        }

        // Editor placement only. Coordinates use integer map units, never native vertices.
        internal static bool ValidFlatBox(int x, int y, int width, int height)
        {
            return width > 0 && height > 0 && x >= short.MinValue && y >= short.MinValue &&
                (long)x + width <= short.MaxValue && (long)y + height <= short.MaxValue;
        }

        private static int ParseCoordinate(string word)
        {
            int value;
            Require(int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
                "invalid false-flat box coordinate.");
            return value;
        }

        private static int ParseIndex(string word)
        {
            int index;
            Require(int.TryParse(word, NumberStyles.Integer, CultureInfo.InvariantCulture, out index) && index >= 0,
                "invalid source index.");
            return index;
        }

        private struct RecordKey : IEquatable<RecordKey>
        {
            private readonly EnhancedKind kind;
            private readonly int receptor, donor;

            internal RecordKey(EnhancedRecord record, bool relationship)
            {
                kind = record.Kind;
                receptor = record.Receptor;
                donor = relationship ? record.Donor : 0;
            }

            public bool Equals(RecordKey other)
            {
                return kind == other.kind && receptor == other.receptor && donor == other.donor;
            }

            public override bool Equals(object obj)
            {
                return obj is RecordKey && Equals((RecordKey)obj);
            }

            public override int GetHashCode()
            {
                return unchecked((((int)kind * 397) ^ receptor) * 397 ^ donor);
            }
        }

        // Validate typed records identically for text input and editor output.
        // The parser additionally checks the input grammar and numeric conversions.
        private static void ValidateRecord(EnhancedRecord record, HashSet<RecordKey> seen)
        {
            bool relationship = IsRelationship(record.Kind);
            if(relationship)
            {
                Require(record.Receptor >= 0 && record.Donor >= 0 && record.Receptor != record.Donor,
                    "invalid relationship indices.");
            }
            else
            {
                Require(record.Receptor >= 0, "invalid source index.");
                switch(record.Kind)
                {
                    case EnhancedKind.FlatBox:
                        Require(ValidFlatBox(record.X, record.Y, record.Width, record.Height),
                            "invalid false-flat box bounds.");
                        break;
                    case EnhancedKind.Clip:
                        Require(record.Donor >= 0 && record.Donor <= 7 &&
                            record.BottomDensity >= 0 && record.BottomDensity <= 7,
                            "clip density must be 0–7.");
                        break;
                    case EnhancedKind.SectorLabel:
                    case EnhancedKind.LineLabel:
                    case EnhancedKind.ThingLabel:
                        Require(!string.IsNullOrEmpty(record.Label), "empty label.");
                        break;
                    case EnhancedKind.Blind:
                    case EnhancedKind.NoBlockmap:
                    case EnhancedKind.MergeSides:
                    case EnhancedKind.NoFlats:
                    case EnhancedKind.NoBsp:
                        break;
                    default: throw new InvalidDataException("ENHANCED: unknown metadata kind.");
                }
            }

            Require(seen.Add(new RecordKey(record, relationship)), relationship ? "duplicate relationship." :
                record.Kind == EnhancedKind.FlatBox ? "duplicate false-flat box." : "duplicate metadata directive.");
        }

        private static void AddRecord(List<EnhancedRecord> records, HashSet<RecordKey> seen, EnhancedRecord record)
        {
            ValidateRecord(record, seen);
            records.Add(record);
        }

        internal static List<EnhancedRecord> Parse(byte[] data)
        {
            Require(data != null && data.Length > 0, "empty authoring metadata.");
            foreach(byte b in data) Require(b != 0 && b < 128, "non-ASCII authoring metadata.");
            List<EnhancedRecord> records = new List<EnhancedRecord>();
            HashSet<RecordKey> seen = new HashSet<RecordKey>();
            bool header = false;
            foreach(string raw in Encoding.ASCII.GetString(data).Split('\n'))
            {
                // A reserved FS2 comment is deliberately invisible to older node
                // builders. BAKED 2 preserves the entire original author payload.
                string trimmed = raw.Trim();
                if(trimmed.StartsWith("# flatbox ", StringComparison.Ordinal) ||
                    trimmed == "# flatbox" || trimmed.StartsWith("# flatbox\t", StringComparison.Ordinal))
                {
                    string[] box = trimmed.Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    Require(header && box.Length == 7, "invalid false-flat box directive.");
                    int sector = ParseIndex(box[2]);
                    int x = ParseCoordinate(box[3]), y = ParseCoordinate(box[4]);
                    int width = ParseCoordinate(box[5]), height = ParseCoordinate(box[6]);
                    AddRecord(records, seen, new EnhancedRecord(EnhancedKind.FlatBox, sector, 0, null, -1, x, y, width, height));
                    continue;
                }
                string line = raw;
                int comment = line.IndexOf('#');
                if(comment >= 0) line = line.Substring(0, comment);
                string[] w = line.Split(new char[] { ' ', '\t', '\r', '\v', '\f' }, StringSplitOptions.RemoveEmptyEntries);
                if(w.Length == 0) continue;
                if(!header)
                {
                    Require(w.Length == 1 && w[0] == "FS2", "expected FS2 header.");
                    header = true;
                    continue;
                }
                EnhancedKind kind;
                if(w[0] == "clip" || w[0] == "blind" || w[0] == "noblockmap" || w[0] == "mergesides" || w[0] == "noflats" || w[0] == "nobsp" || w[0] == "label")
                {
                    int index, value = 0, bottom = -1;
                    string label = null;
                    if(w[0] == "label")
                    {
                        Require(w.Length == 4, "invalid label directive.");
                        Require(w[1] == "sector" || w[1] == "line" || w[1] == "thing", "invalid label element type.");
                        kind = w[1] == "sector" ? EnhancedKind.SectorLabel :
                               w[1] == "line" ? EnhancedKind.LineLabel : EnhancedKind.ThingLabel;
                        index = ParseIndex(w[2]);
                        label = DecodeLabel(w[3]);
                    }
                    else
                    {
                        Require(w[0] == "clip" ? w.Length == 3 || w.Length == 4 : w.Length == 2, "invalid build option.");
                        kind = w[0] == "clip" ? EnhancedKind.Clip : w[0] == "blind" ? EnhancedKind.Blind :
                            w[0] == "noblockmap" ? EnhancedKind.NoBlockmap : w[0] == "mergesides" ? EnhancedKind.MergeSides :
                            w[0] == "noflats" ? EnhancedKind.NoFlats : EnhancedKind.NoBsp;
                        index = ParseIndex(w[1]);
                        if(kind == EnhancedKind.Clip)
                        {
                            value = ParseIndex(w[2]);
                            bottom = w.Length == 4 ? ParseIndex(w[3]) : value;
                        }
                    }
                    AddRecord(records, seen, new EnhancedRecord(kind, index, value, label, bottom));
                    continue;
                }
                switch(w[0])
                {
                    case "surface":
                        Require(w.Length == 3 || w.Length == 4, "invalid surface relationship.");
                        Require(w.Length == 3 || w[3] == "floor" || w[3] == "ceiling", "invalid plane selector.");
                        kind = w.Length == 4 && w[3] == "ceiling" ? EnhancedKind.Ceiling : EnhancedKind.Floor;
                        break;
                    case "volume":
                        Require(w.Length == 3, "invalid volume relationship.");
                        kind = EnhancedKind.Volume;
                        break;
                    case "wall":
                        Require(w.Length == 3, "invalid wall relationship.");
                        kind = EnhancedKind.Wall;
                        break;
                    default: throw new InvalidDataException("ENHANCED: unknown directive " + w[0] + ".");
                }
                int receptor, donor;
                bool validReceptor = int.TryParse(w[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out receptor);
                bool validDonor = int.TryParse(w[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out donor);
                Require(validReceptor && validDonor, "invalid relationship indices.");
                AddRecord(records, seen, new EnhancedRecord(kind, receptor, donor));
            }
            Require(header, "missing FS2 header.");
            return records;
        }

        // Null means there are no effects and no ENHANCED lump should be emitted.
        internal static byte[] Encode(IList<EnhancedRecord> records)
        {
            if(records.Count == 0) return null;
            StringBuilder text = new StringBuilder("FS2\n");
            HashSet<RecordKey> seen = new HashSet<RecordKey>();
            foreach(EnhancedRecord record in records)
            {
                ValidateRecord(record, seen);
                if(!IsRelationship(record.Kind))
                {
                    string index = record.Receptor.ToString(CultureInfo.InvariantCulture);
                    switch(record.Kind)
                    {
                        case EnhancedKind.FlatBox:
                            text.Append("# flatbox ").Append(index).Append(' ')
                                .Append(record.X.ToString(CultureInfo.InvariantCulture)).Append(' ')
                                .Append(record.Y.ToString(CultureInfo.InvariantCulture)).Append(' ')
                                .Append(record.Width.ToString(CultureInfo.InvariantCulture)).Append(' ')
                                .Append(record.Height.ToString(CultureInfo.InvariantCulture)); break;
                        case EnhancedKind.Clip:
                            text.Append("clip ").Append(index).Append(' ').Append(record.Donor.ToString(CultureInfo.InvariantCulture))
                                .Append(' ').Append(record.BottomDensity.ToString(CultureInfo.InvariantCulture)); break;
                        case EnhancedKind.Blind: text.Append("blind ").Append(index); break;
                        case EnhancedKind.NoBlockmap: text.Append("noblockmap ").Append(index); break;
                        case EnhancedKind.MergeSides: text.Append("mergesides ").Append(index); break;
                        case EnhancedKind.NoFlats: text.Append("noflats ").Append(index); break;
                        case EnhancedKind.NoBsp: text.Append("nobsp ").Append(index); break;
                        case EnhancedKind.SectorLabel:
                        case EnhancedKind.LineLabel:
                        case EnhancedKind.ThingLabel:
                            text.Append("label ").Append(record.Kind == EnhancedKind.SectorLabel ? "sector" :
                                record.Kind == EnhancedKind.LineLabel ? "line" : "thing").Append(' ').Append(index)
                                .Append(' ').Append(EncodeLabel(record.Label)); break;
                        default: throw new InvalidDataException("ENHANCED: unknown metadata kind.");
                    }
                    text.Append('\n');
                    continue;
                }
                string directive = record.Kind == EnhancedKind.Wall ? "wall" :
                    record.Kind == EnhancedKind.Volume ? "volume" : "surface";
                text.Append(directive).Append(' ')
                    .Append(record.Receptor.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(record.Donor.ToString(CultureInfo.InvariantCulture));
                if(record.Kind == EnhancedKind.Floor) text.Append(" floor");
                if(record.Kind == EnhancedKind.Ceiling) text.Append(" ceiling");
                text.Append('\n');
            }
            return Encoding.ASCII.GetBytes(text.ToString());
        }
    }
}
