
#region ================== Namespaces

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using CodeImp.DoomBuilder.Config;

#endregion

namespace CodeImp.DoomBuilder.IO
{
	// Support for "WADs within a WAD", as used by the Doom 64 IWAD:
	// every map is stored as a lump named MAPxx, and the data of that lump
	// is a complete WAD file which holds exactly one map (marker + map lumps).
	internal static class NestedWad
	{
		#region ================== Constants

		// Lump names of nested map WADs must start with this
		public const string MAP_PREFIX = "MAP";

		// WAD header size, and lump table entry size
		private const int HEADER_SIZE = 12;
		private const int ENTRY_SIZE = 16;

		// Alignment of lump data in written WAD files (matches the Doom 64 IWAD)
		private const int ALIGNMENT = 4;

		#endregion

		#region ================== Detection

		// This checks if the lump name is eligible to be a nested map WAD
		public static bool HasMapPrefix(string lumpname)
		{
			return (lumpname != null) && lumpname.ToUpperInvariant().StartsWith(MAP_PREFIX);
		}

		// This checks if the lump data is a valid WAD file and returns the lump names
		// inside it (in order). Returns null when the lump is not a valid WAD.
		public static List<string> ReadLumpNames(Lump lump)
		{
			string type;
			return ReadLumpNames(lump, out type);
		}

		// Same as above, but also returns the WAD type (IWAD or PWAD)
		public static List<string> ReadLumpNames(Lump lump, out string type)
		{
			type = null;

			// Must be big enough to have a header
			if((lump == null) || (lump.Length < HEADER_SIZE)) return null;

			try
			{
				// Read the header
				lump.Stream.Seek(0, SeekOrigin.Begin);
				BinaryReader reader = new BinaryReader(lump.Stream, WAD.ENCODING);
				string wadtype = WAD.ENCODING.GetString(reader.ReadBytes(4));
				if((wadtype != WAD.TYPE_IWAD) && (wadtype != WAD.TYPE_PWAD)) return null;
				int numlumps = reader.ReadInt32();
				int tableoffset = reader.ReadInt32();

				// Validate the header against the size of the lump
				if((numlumps < 1) || (numlumps > 65535)) return null;
				if(tableoffset < HEADER_SIZE) return null;
				if(((long)tableoffset + ((long)numlumps * ENTRY_SIZE)) > (long)lump.Length) return null;

				// Read the lump table
				List<string> names = new List<string>(numlumps);
				lump.Stream.Seek(tableoffset, SeekOrigin.Begin);
				for(int i = 0; i < numlumps; i++)
				{
					reader.ReadInt32();		// offset
					reader.ReadInt32();		// length
					byte[] fixedname = reader.ReadBytes(8);
					if(fixedname.Length < 8) return null;
					names.Add(Lump.MakeNormalName(fixedname, WAD.ENCODING));
				}

				type = wadtype;
				return names;
			}
			catch(Exception)
			{
				// Not readable as a WAD
				return null;
			}
		}

		// This finds the marker lump of the (first) map in a list of lump names, using the
		// same rules as the "Open Map" dialog: a lump that is not a known map lump, followed by
		// enough recognized map lumps to satisfy all the required ones.
		// Returns null when no map is found.
		public static string FindMapMarker(List<string> lumpnames, Configuration cfg)
		{
			if((lumpnames == null) || (cfg == null)) return null;

			IDictionary maplumpnames = cfg.ReadSetting("maplumpnames", new Hashtable());

			// Count how many required lumps we have to find
			int lumpsrequired = 0;
			foreach(DictionaryEntry ml in maplumpnames)
			{
				// Ignore the map header (it will not be found because the name is different)
				if(ml.Key.ToString() != MapManager.CONFIG_MAP_HEADER)
				{
					if(cfg.ReadSetting("maplumpnames." + ml.Key + ".required", false)) lumpsrequired++;
				}
			}

			// Go for all the lumps
			for(int scanindex = 0; scanindex < (lumpnames.Count - 1); scanindex++)
			{
				// Make sure this lump is not part of the map
				if(!maplumpnames.Contains(lumpnames[scanindex]))
				{
					int lumpsfound = 0;
					int checkoffset = 1;

					// Continue while still within bounds and lumps are still recognized
					while(((scanindex + checkoffset) < lumpnames.Count) &&
						  maplumpnames.Contains(lumpnames[scanindex + checkoffset]))
					{
						// Count the lump when it is marked as required
						string lumpname = lumpnames[scanindex + checkoffset];
						if(cfg.ReadSetting("maplumpnames." + lumpname + ".required", false)) lumpsfound++;
						checkoffset++;
					}

					// Map found?
					if(lumpsfound >= lumpsrequired) return lumpnames[scanindex];
				}
			}

			return null;
		}

		// This checks if the lump is a nested WAD (named MAPxx) that holds a map.
		// Returns the name of the map marker inside the nested WAD, or null when it is not a map.
		public static string FindMapMarker(Lump lump, Configuration cfg)
		{
			if((lump == null) || !HasMapPrefix(lump.Name)) return null;
			return FindMapMarker(ReadLumpNames(lump), cfg);
		}

		// This finds a lump by name in a WAD that is a nested map WAD.
		// Returns null when not found or when the lump is not a nested map.
		public static Lump FindNestedMapLump(WAD wad, string lumpname, Configuration cfg, out string markername)
		{
			markername = null;
			if(!HasMapPrefix(lumpname)) return null;

			Lump lump = wad.FindLump(lumpname);
			if(lump == null) return null;

			markername = FindMapMarker(lump, cfg);
			if(markername == null) return null;
			return lump;
		}

		#endregion

		#region ================== Extract

		// This copies the data of a lump to a file on disk.
		public static void ExtractLump(Lump lump, string filename)
		{
			using(FileStream output = File.Create(filename))
				lump.CopyTo(output, new byte[Lump.COPY_BUFFER_SIZE]);
		}

		#endregion

		#region ================== Write

		// A lump to write: either a range of an existing stream or new data.
		// Keep original directory names as raw bytes, including unusual names.
		private sealed class LumpData
		{
			internal readonly byte[] Name;
			internal readonly int Length;
			private readonly Stream source;
			private readonly int offset;
			private readonly byte[] data;

			internal LumpData(byte[] name, Stream source, int offset, int length)
			{
				Name = name;
				Length = length;
				this.source = source;
				this.offset = offset;
			}

			internal LumpData(byte[] name, byte[] data)
			{
				Name = name;
				Length = data.Length;
				this.data = data;
			}

			internal string ReadWadType()
			{
				if(Length < 4) return "";
				byte[] bytes = data ?? ReadBytes(source, offset, 4);
				return bytes.Length < 4 ? "" : WAD.ENCODING.GetString(bytes, 0, 4);
			}

			internal void WriteTo(Stream destination, byte[] buffer)
			{
				if(Length == 0) return;
				if(data != null) destination.Write(data, 0, Length);
				else
				{
					source.Seek(offset, SeekOrigin.Begin);
					Lump.CopyBytes(source, destination, Length, buffer);
				}
			}
		}

		// This builds a WAD file in memory from all the lumps of the given WAD.
		// Allocate the final byte array once, rather than growing and copying it.
		public static byte[] Serialize(WAD source, string type)
		{
			List<LumpData> lumps = new List<LumpData>(source.Lumps.Count);
			foreach(Lump lump in source.Lumps)
				lumps.Add(new LumpData(lump.FixedName, lump.Stream, 0, lump.Length));

			int tableoffset;
			int[] offsets = GetOffsets(lumps, out tableoffset);
			byte[] data = new byte[checked(tableoffset + lumps.Count * ENTRY_SIZE)];
			using(MemoryStream ms = new MemoryStream(data, true))
				WriteWad(ms, type, lumps, offsets, tableoffset);
			return data;
		}

		// This writes a nested map WAD (as the data of a lump) into the WAD file 'targetfile'.
		//
		// - When the target file contains a lump named 'oldname' that is a nested WAD, that lump is
		//   replaced (and renamed to 'newname') and the WAD type of the existing nested WAD is kept.
		// - When the target file does not exist, or has no lump 'oldname', the lump is added at the end.
		// - When the target file has a lump 'oldname' that is NOT a nested WAD, an IOException is thrown
		//   and the target file is not touched.
		//
		// 'nestedwad' is the complete data of the nested WAD, 'defaulttype' is the type (IWAD/PWAD)
		// that is used when there is no existing nested WAD to take the type from.
		// The target file is rewritten completely, all other lumps and the type of the target
		// WAD are preserved.
		public static void WriteMapLump(string targetfile, string oldname, string newname, byte[] nestedwad, string defaulttype)
		{
			string tempfile = targetfile + ".nestedtmp";
			long longold = Lump.MakeLongName(oldname);

			using(FileStream source = OpenExistingWad(targetfile))
			{
				string sourcetype = WAD.TYPE_PWAD;
				List<LumpData> lumps = source == null ? new List<LumpData>() : ReadDirectory(source, out sourcetype);

				// Find the first lump to replace.
				int replaceindex = -1;
				for(int i = 0; i < lumps.Count; i++)
				{
					if(Lump.MakeLongName(Lump.MakeNormalName(lumps[i].Name, WAD.ENCODING)) == longold)
					{
						replaceindex = i;
						break;
					}
				}

				string nestedtype = defaulttype;
				if(replaceindex >= 0)
				{
					// Only the four type bytes are needed from the old map.
					nestedtype = lumps[replaceindex].ReadWadType();
					if((nestedtype != WAD.TYPE_IWAD) && (nestedtype != WAD.TYPE_PWAD))
						throw new IOException("The target file already has a lump named " + oldname + " which is not a nested map WAD.");
				}

				SetType(nestedwad, nestedtype);
				LumpData replacement = new LumpData(Lump.MakeFixedName(newname, WAD.ENCODING), nestedwad);
				if(replaceindex >= 0) lumps[replaceindex] = replacement;
				else lumps.Add(replacement);

				// Copy unchanged lumps directly from the old file into the new one.
				WriteWadFile(tempfile, sourcetype, lumps);
			}

			// Close the source before the existing file-swap operation.
			if(File.Exists(targetfile)) File.Delete(targetfile);
			File.Move(tempfile, targetfile);
		}

		// This reads the data of a top-level lump from a WAD file on disk.
		// Returns null when the file or the lump does not exist, or when the file is not a valid WAD.
		// The file is opened read-only and is closed again before returning.
		public static byte[] ReadTopLevelLump(string wadfile, string lumpname)
		{
			if(string.IsNullOrEmpty(wadfile) || !File.Exists(wadfile)) return null;
			long longname = Lump.MakeLongName(lumpname);

			try
			{
				using(FileStream fs = new FileStream(wadfile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
				{
					if(fs.Length < HEADER_SIZE) return null;
					BinaryReader reader = new BinaryReader(fs, WAD.ENCODING);
					string wadtype = WAD.ENCODING.GetString(reader.ReadBytes(4));
					if((wadtype != WAD.TYPE_IWAD) && (wadtype != WAD.TYPE_PWAD)) return null;
					int numlumps = reader.ReadInt32();
					int tableoffset = reader.ReadInt32();
					if((numlumps < 0) || (tableoffset < HEADER_SIZE) || (((long)tableoffset + ((long)numlumps * ENTRY_SIZE)) > fs.Length)) return null;

					// Walk the lump table. When a name occurs more than once, the first one is used,
					// which is also what WAD.FindLump does.
					fs.Seek(tableoffset, SeekOrigin.Begin);
					for(int i = 0; i < numlumps; i++)
					{
						int offset = reader.ReadInt32();
						int length = reader.ReadInt32();
						byte[] fixedname = reader.ReadBytes(8);
						if(Lump.MakeLongName(Lump.MakeNormalName(fixedname, WAD.ENCODING)) == longname)
							return ReadBytes(fs, offset, length);
					}
				}
			}
			catch(IOException) { }
			catch(UnauthorizedAccessException) { }

			return null;
		}

		// This adds, replaces or removes top-level lumps in the WAD file 'targetfile'.
		// For every entry in 'lumps' the key is the lump name. When the value is null or empty,
		// the lump is removed from the file (all lumps with that name). Otherwise every lump with that name
		// is replaced in place, or the lump is added at the end of the file when there is none.
		// All other lumps and the WAD type are preserved. When the target file does not exist, it is created as a PWAD.
		public static void WriteTopLevelLumps(string targetfile, IDictionary<string, byte[]> lumps)
		{
			if((lumps == null) || (lumps.Count == 0)) return;

			string tempfile = targetfile + ".lumptmp";
			using(FileStream source = OpenExistingWad(targetfile))
			{
				string sourcetype = WAD.TYPE_PWAD;
				List<LumpData> entries = source == null ? new List<LumpData>() : ReadDirectory(source, out sourcetype);

				// Apply changes in the original order, preserving duplicate-name rules.
				foreach(KeyValuePair<string, byte[]> kv in lumps)
				{
					long longname = Lump.MakeLongName(kv.Key);
					bool remove = (kv.Value == null) || (kv.Value.Length == 0);
					bool replaced = false;

					for(int i = entries.Count - 1; i >= 0; i--)
					{
						if(Lump.MakeLongName(Lump.MakeNormalName(entries[i].Name, WAD.ENCODING)) != longname) continue;

						if(remove) entries.RemoveAt(i);
						else
						{
							// Replace all occurrences in place, retaining their exact names.
							entries[i] = new LumpData(entries[i].Name, kv.Value);
							replaced = true;
						}
					}

					if(!remove && !replaced)
						entries.Add(new LumpData(Lump.MakeFixedName(kv.Key, WAD.ENCODING), kv.Value));
				}

				WriteWadFile(tempfile, sourcetype, entries);
			}

			if(File.Exists(targetfile)) File.Delete(targetfile);
			File.Move(tempfile, targetfile);
		}

		// Both rewriting operations use the same directory reader. Null represents
		// the old behavior of creating a new WAD for a missing or too-small file.
		private static FileStream OpenExistingWad(string filename)
		{
			if(!File.Exists(filename) || new FileInfo(filename).Length < HEADER_SIZE) return null;
			return new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		}

		private static List<LumpData> ReadDirectory(FileStream source, out string type)
		{
			BinaryReader reader = new BinaryReader(source, WAD.ENCODING);
			type = WAD.ENCODING.GetString(reader.ReadBytes(4));
			if((type != WAD.TYPE_IWAD) && (type != WAD.TYPE_PWAD))
				throw new IOException("The target file is not a valid WAD file.");

			int numlumps = reader.ReadInt32();
			int tableoffset = reader.ReadInt32();
			long filesize = source.Length;
			if((numlumps < 0) || (tableoffset < HEADER_SIZE) || ((long)tableoffset + (long)numlumps * ENTRY_SIZE > filesize))
				throw new IOException("The target file has an invalid lump table.");

			List<LumpData> lumps = new List<LumpData>(numlumps);
			source.Seek(tableoffset, SeekOrigin.Begin);
			for(int i = 0; i < numlumps; i++)
			{
				int offset = reader.ReadInt32();
				int length = reader.ReadInt32();
				byte[] name = reader.ReadBytes(8);

				// Zero-length markers need no readable data range. Invalid nonempty
				// entries must not silently turn into empty lumps during a save.
				if(name.Length != 8 || length < 0 || (length > 0 && (offset < 0 || (long)offset + length > filesize)))
					throw new IOException("The target file has an invalid lump data range.");

				lumps.Add(new LumpData(name, source, offset, length));
			}
			return lumps;
		}

		// This reads a block of bytes from a stream
		private static byte[] ReadBytes(Stream s, int offset, int length)
		{
			if((length <= 0) || (offset < 0) || (((long)offset + length) > s.Length)) return new byte[0];
			byte[] data = new byte[length];
			s.Seek(offset, SeekOrigin.Begin);
			int read = 0;
			while(read < length)
			{
				int n = s.Read(data, read, length - read);
				if(n <= 0) break;
				read += n;
			}
			return data;
		}

		// This sets the WAD type in the header of WAD data
		private static void SetType(byte[] wad, string type)
		{
			byte[] t = WAD.ENCODING.GetBytes(type);
			for(int i = 0; i < 4; i++) wad[i] = t[i];
		}

		// Compute the same four-byte alignment as the original nested WAD writer.
		private static long AlignOffset(long offset)
		{
			return (offset + ALIGNMENT - 1) & ~(long)(ALIGNMENT - 1);
		}

		private static int[] GetOffsets(List<LumpData> lumps, out int tableoffset)
		{
			int[] offsets = new int[lumps.Count];
			long position = HEADER_SIZE;
			for(int i = 0; i < lumps.Count; i++)
			{
				position = AlignOffset(position);
				offsets[i] = checked((int)position);
				position += lumps[i].Length;
			}
			tableoffset = checked((int)AlignOffset(position));
			return offsets;
		}

		private static void WriteWadFile(string filename, string type, List<LumpData> lumps)
		{
			int tableoffset;
			int[] offsets = GetOffsets(lumps, out tableoffset);
			using(FileStream fs = new FileStream(filename, FileMode.Create, FileAccess.Write, FileShare.None))
				WriteWad(fs, type, lumps, offsets, tableoffset);
		}

		// Common serializer for a nested map in memory and an outer WAD on disk.
		private static void WriteWad(Stream output, string type, List<LumpData> lumps, int[] offsets, int tableoffset)
		{
			BinaryWriter writer = new BinaryWriter(output, WAD.ENCODING);
			byte[] buffer = new byte[Lump.COPY_BUFFER_SIZE];

			// Header. The final table offset is known before any data is written.
			writer.Write(WAD.ENCODING.GetBytes(type));
			writer.Write(lumps.Count);
			writer.Write(tableoffset);

			for(int i = 0; i < lumps.Count; i++)
			{
				Align(output, writer);
				lumps[i].WriteTo(output, buffer);
			}

			Align(output, writer);
			for(int i = 0; i < lumps.Count; i++)
			{
				writer.Write(offsets[i]);
				writer.Write(lumps[i].Length);
				writer.Write(lumps[i].Name, 0, 8);
			}
			writer.Flush();
		}

		private static void Align(Stream output, BinaryWriter writer)
		{
			while((output.Position % ALIGNMENT) != 0) writer.Write((byte)0);
		}

		#endregion
	}
}
