
#region ================== Copyright (c) 2007 Pascal vd Heiden

/*
 * Copyright (c) 2007 Pascal vd Heiden, www.codeimp.com
 * This program is released under GNU General Public License
 * 
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 * 
 */

#endregion

#region ================== Namespaces

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Config;
using CodeImp.DoomBuilder.Rendering;

#endregion

namespace CodeImp.DoomBuilder.Data
{
	internal sealed class WADReader : IDisposable
	{
		#region ================== Constants

		#endregion

		#region ================== Structures

		private struct LumpRange
		{
			public int start;
			public int end;
		}

		#endregion

		#region ================== Variables

		// Source
		private WAD file;
		private readonly DataLocation location;
		private ResourceTextureSet textureset;
		private bool isdisposed;
		private bool issuspended;
		private bool is_iwad;
		
		// Lump ranges
		private List<LumpRange> spriteranges;
		private List<LumpRange> textureranges;
		
		#endregion

		#region ================== Properties

		public bool IsIWAD { get { return is_iwad; } }
		public DataLocation Location { get { return location; } }
		public ResourceTextureSet TextureSet { get { return textureset; } }

		#endregion

		#region ================== Constructor / Disposer

		// Constructor
		public WADReader(DataLocation dl)
		{
			location = dl;
			textureset = new ResourceTextureSet(Path.GetFileName(location.location), dl);
			General.WriteLogLine("Opening WAD resource '" + location.location + "'");

			// Initialize
			file = new WAD(location.location, true);
			is_iwad = (file.Type == WAD.TYPE_IWAD);
			spriteranges = new List<LumpRange>();
			textureranges = new List<LumpRange>();
			
			// Find ranges
			FindRanges(spriteranges, General.Map.Config.SpriteRanges, "sprites");
			FindRanges(textureranges, General.Map.Config.TextureRanges, "textures");

			// We have no destructor
			GC.SuppressFinalize(this);
		}

		// Disposer
		public void Dispose()
		{
			// Not already disposed?
			if(!isdisposed)
			{
				General.WriteLogLine("Closing WAD resource '" + location.location + "'");

				// Clean up
				file.Dispose();
				
				// Done
				textureset = null;
				isdisposed = true;
			}
		}

		#endregion

		#region ================== Management

		// This suspends use of this resource
		public void Suspend()
		{
			file.Dispose();
			issuspended = true;
		}

		// This resumes use of this resource
		public void Resume()
		{
			file = new WAD(location.location, true);
			is_iwad = (file.Type == WAD.TYPE_IWAD);
			issuspended = false;
		}

		// This fills a ranges list
		private void FindRanges(List<LumpRange> ranges, IDictionary rangeinfos, string rangename)
		{
			foreach(DictionaryEntry r in rangeinfos)
			{
				// Read start and end
				string rangestart = General.Map.Config.ReadSetting(rangename + "." + r.Key + ".start", "");
				string rangeend = General.Map.Config.ReadSetting(rangename + "." + r.Key + ".end", "");
				if((rangestart.Length > 0) && (rangeend.Length > 0))
				{
					// Find ranges
					int startindex = file.FindLumpIndex(rangestart);
					while(startindex > -1)
					{
						LumpRange range = new LumpRange();
						range.start = startindex;
						range.end = file.FindLumpIndex(rangeend, startindex);
						if(range.end > -1)
						{
							ranges.Add(range);
							startindex = file.FindLumpIndex(rangestart, range.end);
						}
						else
						{
							startindex = -1;
						}
					}
				}
			}
		}
		
		#endregion

		#region ================== Palette

		// Load a Doom 64 thing palette from its own resource lump.
		public Playpal LoadThingPalette(string palname)
		{
			using(Stream data = GetLumpData(palname))
				return data == null ? null : new Playpal(data);
		}

		#endregion

		#region ================== Lumps

		// This returns the data of a lump by name
		public Stream GetLumpData(string name)
		{
			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			Lump lump = file.FindLump(name);
			if(lump != null) return new MemoryStream(lump.Stream.ReadAllBytes());
			return null;
		}

		#endregion

		#region ================== Textures

        // Doom 64 texture name hash (16 bit). Maps only store this hash, not the name.
        internal static uint GetTextureNameHash(string name)
        {
            uint hash = 1315423911;

            for (int i = 0; i < name.Length && name[i] != '\0'; i++)
            {
                char c = name[i];
                // The usual WAD names are already uppercase ASCII. Preserve the previous
                // culture-sensitive single-character conversion for all other letters.
                if (c > 127 || (c >= 'a' && c <= 'z'))
                    c = c.ToString().ToUpper()[0];

                hash ^= ((hash << 5) + c + (hash >> 2));
            }

            return hash % 65536;
        }

		// This returns the names of the textures of this WAD in the order the KEX Doom 64 game loads them:
		// the T_START..T_END ranges when present, otherwise the TT_START..TT_END ranges.
		internal List<string> GetTextureNamesInOrder()
		{
			List<string> names = new List<string>();
			if(issuspended) return names;

			List<LumpRange> use = new List<LumpRange>();
			foreach(LumpRange range in textureranges)
				if(string.Equals(file.Lumps[range.start].Name, "T_START", StringComparison.OrdinalIgnoreCase)) use.Add(range);
			if(use.Count == 0) use = textureranges;

			foreach(LumpRange range in use)
				for(int i = range.start + 1; i < range.end; i++)
					if(file.Lumps[i].Length > 0) names.Add(file.Lumps[i].Name);

			return names;
		}

		// This loads the textures
		public ICollection<ImageData> LoadTextures()
		{
			List<ImageData> images = new List<ImageData>();

			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			// Read ranges from configuration
			foreach(LumpRange range in textureranges)
			{
				// Load texture range
				LoadTexturesRange(range.start, range.end, images);
			}
			
			// Return result
			return images;
		}
		
		// This loads a range of textures
		private void LoadTexturesRange(int startindex, int endindex, List<ImageData> images)
		{
			// Determine default scale
			float defaultscale = General.Map.Config.DefaultTextureScale;
			
			// Go for all lumps between start and end exclusive
			for(int i = startindex + 1; i < endindex; i++)
			{
				// Lump not zero length?
				if(file.Lumps[i].Length > 0)
				{
					// Make the image
					SimpleTextureImage image = new SimpleTextureImage(file.Lumps[i].Name, file.Lumps[i].Name, defaultscale, defaultscale);
					
					// Add image to collection
					images.Add(image);
				}
				else
				{
					// Can't load image without name
					General.ErrorLogger.Add(ErrorType.Error, "Can't load an unnamed texture from lump index " + i + ". Please consider giving names to your resources.");
				}
			}
		}

		// The returned bytes belong to the caller; palette variants may modify them.
		public byte[] GetTextureBytes(string name)
		{
			Lump lump = FindRangeLump(textureranges, name);
			return lump == null ? null : lump.Stream.ReadAllBytes();
		}

		public byte[] GetSpriteBytes(string name)
		{
			Lump lump = FindRangeLump(spriteranges, name);
			return lump == null ? null : lump.Stream.ReadAllBytes();
		}

		private Lump FindRangeLump(List<LumpRange> ranges, string name)
		{
			if(issuspended) throw new Exception("Data reader is suspended");

			foreach(LumpRange range in ranges)
			{
				Lump lump = file.FindLump(name, range.start, range.end);
				if(lump != null) return lump;
			}
			return null;
		}

		#endregion

		#region ================== Sprite

		// This returns the names of all lumps in the sprite ranges
		public IEnumerable<string> GetSpriteNames()
		{
			// Error when suspended
			if(issuspended) throw new Exception("Data reader is suspended");

			List<string> names = new List<string>();
			foreach(LumpRange range in spriteranges)
			{
				for(int i = range.start + 1; i < range.end; i++)
					names.Add(file.Lumps[i].Name);
			}

			return names;
		}

		// Check the directory without allocating or reading the image data.
		public bool GetSpriteExists(string name)
		{
			return FindRangeLump(spriteranges, name) != null;
		}

		#endregion

	}
}
