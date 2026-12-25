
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
using System.Windows.Forms;
using System.IO;
using System.Reflection;
using System.Diagnostics;
using CodeImp.DoomBuilder.Windows;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.Actions;
using CodeImp.DoomBuilder.Config;
using CodeImp.DoomBuilder.Plugins;
using CodeImp.DoomBuilder.Compilers;
using CodeImp.DoomBuilder.VisualModes;

#endregion

namespace CodeImp.DoomBuilder
{
	public sealed class MapManager
	{
		#region ================== Constants

		// Map header name in temporary file
		internal const string TEMP_MAP_HEADER = "TEMPMAP";
		internal const string BUILD_MAP_HEADER = "MAP01";
		public const string CONFIG_MAP_HEADER = "~MAP";

		// Global script lumps. These are not part of a map: they are stored as separate lumps
		// in the PWAD and replace the lump of the same name in engine memory when present.
		internal const string LUMP_MAPINFO = "MAPINFO";
		internal const string LUMP_ANIMDEFS = "ANIMDEFS";
		internal const string LUMP_SKYDEFS = "SKYDEFS";
		internal static readonly string[] GLOBAL_SCRIPT_LUMPS = new string[] { LUMP_MAPINFO, LUMP_ANIMDEFS, LUMP_SKYDEFS };

		#endregion

		#region ================== Variables

		// Status
		private bool changed;
		private bool scriptschanged;
		
		// Map information
		private string filetitle;
		private string filepathname;
		private bool checkingresources;
		private string temppath;

		// Nested map information: set when the map was loaded from a WAD file within the
		// WAD file (like the maps in the Doom 64 IWAD). Such a map is written back the same way.
		private bool nestedmap;
		private string nestedmarker;	// Name of the map marker lump inside the nested WAD
		private string nestedtype;		// Type (IWAD/PWAD) of the nested WAD

		// Main objects
		private MapSet map;
		private MapSetIO io;
		private MapOptions options;
		private ConfigurationInfo configinfo;
		private GameConfiguration config;
		private DataManager data;
		private D3DDevice graphics;
		private Renderer2D renderer2d;
		private Renderer3D renderer3d;
		private WAD tempwad;

		// Edited global script lumps (ANIMDEFS, MAPINFO, SKYDEFS) that are written to the PWAD when saving.
		// A null value means that the lump must be removed from the PWAD.
		private Dictionary<string, byte[]> globallumps = new Dictionary<string, byte[]>();
		private bool animdefschanged;

		// Names of the sky flats defined in SKYDEFS (null when they must be read again)
		private HashSet<string> skyflatnames;
		private Dictionary<string, SkyDefs.Definition> skydefinitions;
		private bool skydefinitionsdirty = true;
		private GridSetup grid;
		private UndoManager undoredo;
		private CopyPasteManager copypaste;
		private Launcher launcher;
		private ThingsFilter thingsfilter;
		private ScriptEditorForm scriptwindow;
		private List<CompilerError> errors;
		private VisualCamera visualcamera;

        // villsa
        private List<uint> hashkeys;
        private List<string> hashkeynames;

		// The texture hashes stored in the map file are only valid until they have been resolved
		// to texture names while loading the map. After that the names are authoritative, so a
		// resources reload must not resolve the (now stale) hashes again.
		private bool resolvetexturehashes = true;
		
		// Disposing
		private bool isdisposed = false;

		#endregion

		#region ================== Properties

        // villsa
        public List<uint> TextureHashKey { get { return hashkeys; } }
        public List<string> TextureHashName { get { return hashkeynames; } }
        public bool ResolveTextureHashes { get { return resolvetexturehashes; } }

		public string FilePathName { get { return filepathname; } }
		public string FileTitle { get { return filetitle; } }
		public string TempPath { get { return temppath; } }
		public bool IsNestedWadMap { get { return nestedmap; } }
		public MapOptions Options { get { return options; } }
		public MapSet Map { get { return map; } }
		public DataManager Data { get { return data; } }
		public bool IsChanged { get { return changed | CheckScriptChanged(); } set { changed |= value; General.MainWindow.UpdateMapChangedStatus(); } }
		public bool IsDisposed { get { return isdisposed; } }
		internal D3DDevice Graphics { get { return graphics; } }
		public IRenderer2D Renderer2D { get { return renderer2d; } }
		public IRenderer3D Renderer3D { get { return renderer3d; } }
		internal Renderer2D CRenderer2D { get { return renderer2d; } }
		internal Renderer3D CRenderer3D { get { return renderer3d; } }
		public GameConfiguration Config { get { return config; } }
		internal ConfigurationInfo ConfigSettings { get { return configinfo; } }
		public GridSetup Grid { get { return grid; } }
		public UndoManager UndoRedo { get { return undoredo; } }
		internal CopyPasteManager CopyPaste { get { return copypaste; } }
		public IMapSetIO FormatInterface { get { return io; } }
		internal Launcher Launcher { get { return launcher; } }
		public ThingsFilter ThingsFilter { get { return thingsfilter; } }
		internal List<CompilerError> Errors { get { return errors; } }
		internal ScriptEditorForm ScriptEditor { get { return scriptwindow; } }
		public VisualCamera VisualCamera { get { return visualcamera; } set { visualcamera = value; } }
		public bool IsScriptsWindowOpen { get { return (scriptwindow != null) && !scriptwindow.IsDisposed; } }
		
		#endregion

		#region ================== Constructor / Disposer

		// Constructor
		internal MapManager()
		{
			// We have no destructor
			GC.SuppressFinalize(this);

			// Create temporary path
			temppath = General.MakeTempDirname();
			Directory.CreateDirectory(temppath);
			General.WriteLogLine("Temporary directory:  " + temppath);

			// Basic objects
			grid = new GridSetup();
			undoredo = new UndoManager();
			copypaste = new CopyPasteManager();
			launcher = new Launcher(this);
			thingsfilter = new NullThingsFilter();
			errors = new List<CompilerError>();

            // villsa
            hashkeys = new List<uint>();
            hashkeynames = new List<string>();
		}
		
		// Disposer
		internal bool Dispose()
		{
			// Not already disposed?
			if(!isdisposed)
			{
				// Let the plugins know
				General.Plugins.OnMapCloseBegin();
				
				// Stop processing
				General.MainWindow.StopProcessing();
				
				// Close script editor
				CloseScriptEditor(false);
				
				// Change to no mode
				General.Editing.ChangeMode((EditMode)null);
				
				// Unbind any methods
				General.Actions.UnbindMethods(this);
				
				// Dispose
				if(grid != null) grid.Dispose();
				if(launcher != null) launcher.Dispose();
				if(copypaste != null) copypaste.Dispose();
				if(undoredo != null) undoredo.Dispose();
				General.WriteLogLine("Unloading data resources...");
				if(data != null) data.Dispose();
				General.WriteLogLine("Closing temporary file...");
				if(tempwad != null) tempwad.Dispose();
				General.WriteLogLine("Unloading map data...");
				if(map != null) map.Dispose();
				General.WriteLogLine("Stopping graphics device...");
				if(renderer2d != null) renderer2d.Dispose();
				if(renderer3d != null) renderer3d.Dispose();
				if(graphics != null) graphics.Dispose();
				visualcamera = null;
				grid = null;
				launcher = null;
				copypaste = null;
				undoredo = null;
				data = null;
				tempwad = null;
				map = null;
				renderer2d = null;
				renderer3d = null;
				graphics = null;

                // villsa
                hashkeys = null;
                hashkeynames = null;
				
				// We may spend some time to clean things up here
				GC.Collect();
				
				// Remove temp file
				General.WriteLogLine("Removing temporary directory...");
				try { Directory.Delete(temppath, true); } catch(Exception e)
				{
					General.WriteLogLine(e.GetType().Name + ": " + e.Message);
					General.WriteLogLine("Failed to remove temporary directory!");
				}
				
				// Let the plugins know
				General.Plugins.OnMapCloseEnd();
				
				// Done
				isdisposed = true;
				return true;
			}
			else
			{
				// Already closed
				return true;
			}
		}

		#endregion

		#region ================== New / Open
		
		// Initializes for a new map
		internal bool InitializeNewMap(MapOptions options)
		{
			string tempfile;
			
			// Apply settings
			this.filetitle = "unnamed.wad";
			this.filepathname = "";
			this.changed = false;
			this.options = options;

			General.WriteLogLine("Creating new map '" + options.CurrentName + "' with configuration '" + options.ConfigFile + "'");

			// Initiate graphics
			General.WriteLogLine("Initializing graphics device...");
			graphics = new D3DDevice(General.MainWindow.Display);
			if(!graphics.Initialize()) return false;
			
			// Create renderers
			renderer2d = new Renderer2D(graphics);
			renderer3d = new Renderer3D(graphics);
			
			// Load game configuration
			General.WriteLogLine("Loading game configuration...");
			configinfo = General.GetConfigurationInfo(options.ConfigFile);
			config = new GameConfiguration(General.LoadGameConfiguration(options.ConfigFile));
			configinfo.ApplyDefaults(config);
			General.Editing.UpdateCurrentEditModes();
			
			// Create map data
			map = new MapSet();
			
			// Create temp wadfile
			tempfile = General.MakeTempFilename(temppath);
			General.WriteLogLine("Creating temporary file: " + tempfile);
			#if DEBUG
				tempwad = new WAD(tempfile);
			#else
				try { tempwad = new WAD(tempfile); }
				catch(Exception e)
				{
					General.ShowErrorMessage("Error while creating a temporary wad file:\n" + e.GetType().Name + ": " + e.Message, MessageBoxButtons.OK);
					return false;
				}
			#endif
			
			// Read the map from temp file
			General.WriteLogLine("Initializing map format interface " + config.FormatInterface + "...");
			io = MapSetIO.Create(config.FormatInterface, tempwad, this);

			// Create required lumps
			General.WriteLogLine("Creating map data structures...");
			tempwad.Insert(TEMP_MAP_HEADER, 0, 0);
			io.Write(map, TEMP_MAP_HEADER, 1);
			CreateRequiredLumps(tempwad, TEMP_MAP_HEADER);
			
			// Load data manager
			General.WriteLogLine("Loading data resources...");
			data = new DataManager();
			data.Load(configinfo.Resources, options.Resources);
			
			// Update structures
			options.ApplyGridSettings();
			map.UpdateConfiguration();
			map.Update();
			thingsfilter.Update();
			
			// Bind any methods
			General.Actions.BindMethods(this);

			// Set defaults
			this.visualcamera = new VisualCamera();
			General.Editing.ChangeMode(configinfo.StartMode);
			ClassicMode cmode = (General.Editing.Mode as ClassicMode);
			if(cmode != null) cmode.SetZoom(0.5f);
			renderer2d.SetViewMode((ViewMode)General.Settings.DefaultViewMode);
			General.Settings.SetDefaultThingFlags(config.DefaultThingFlags);
			
			// Success
			this.changed = false;
			General.WriteLogLine("Map creation done");
			General.MainWindow.UpdateMapChangedStatus();
			return true;
		}

		// Initializes for an existing map
		internal bool InitializeOpenMap(string filepathname, MapOptions options)
		{
			WAD mapwad;
			string tempfile;
			DataLocation maplocation;
			
			// Apply settings
			this.filetitle = Path.GetFileName(filepathname);
			this.filepathname = filepathname;
			this.changed = false;
			this.options = options;
			
			General.WriteLogLine("Opening map '" + options.CurrentName + "' with configuration '" + options.ConfigFile + "'");

			// Initiate graphics
			General.WriteLogLine("Initializing graphics device...");
			graphics = new D3DDevice(General.MainWindow.Display);
			if(!graphics.Initialize()) return false;

			// Create renderers
			renderer2d = new Renderer2D(graphics);
			renderer3d = new Renderer3D(graphics);

			// Load game configuration
			General.WriteLogLine("Loading game configuration...");
			configinfo = General.GetConfigurationInfo(options.ConfigFile);
			config = new GameConfiguration(General.LoadGameConfiguration(options.ConfigFile));
			configinfo.ApplyDefaults(config);
			General.Editing.UpdateCurrentEditModes();
			
			// Create map data
			map = new MapSet();
			
			// Create temp wadfile
			tempfile = General.MakeTempFilename(temppath);
			General.WriteLogLine("Creating temporary file: " + tempfile);
			#if DEBUG
				tempwad = new WAD(tempfile);
			#else
				try { tempwad = new WAD(tempfile); }
				catch(Exception e)
				{
					General.ShowErrorMessage("Error while creating a temporary wad file:\n" + e.GetType().Name + ": " + e.Message, MessageBoxButtons.OK);
					return false;
				}
			#endif
			
			// Now open the map file
			General.WriteLogLine("Opening source file: " + filepathname);
			#if DEBUG
				mapwad = new WAD(filepathname, true);
			#else
				try { mapwad = new WAD(filepathname, true); }
				catch(Exception e)
				{
					General.ShowErrorMessage("Error while opening source wad file:\n" + e.GetType().Name + ": " + e.Message, MessageBoxButtons.OK);
					return false;
				}
			#endif
			
			// Is the map a WAD file within the WAD file (like in the Doom 64 IWAD)?
			string foundmarker;
			Lump nestedlump = NestedWad.FindNestedMapLump(mapwad, options.CurrentName,
									General.LoadGameConfiguration(options.ConfigFile), out foundmarker);
			if(nestedlump != null)
			{
				// Extract the nested WAD to a temporary file and open it
				General.WriteLogLine("Map " + options.CurrentName + " is a WAD file within the WAD file, map marker is " + foundmarker);
				string innertype;
				NestedWad.ReadLumpNames(nestedlump, out innertype);
				string innerfile = General.MakeTempFilename(temppath);
				WAD innerwad = null;
				try
				{
					NestedWad.ExtractLump(nestedlump, innerfile);
					innerwad = new WAD(innerfile, true);
				}
				catch(Exception e)
				{
					if(innerwad != null) innerwad.Dispose();
					mapwad.Dispose();
					General.ShowErrorMessage("Error while opening the map WAD within the source wad file:\n" + e.GetType().Name + ": " + e.Message, MessageBoxButtons.OK);
					return false;
				}

				// Copy the map lumps to the temp file
				General.WriteLogLine("Copying map lumps to temporary file...");
				CopyLumpsByType(innerwad, foundmarker, tempwad, TEMP_MAP_HEADER,
								true, true, true, true);

				// Done with the nested WAD
				innerwad.Dispose();
				try { File.Delete(innerfile); } catch(Exception) { }

				// Remember that this map must be saved as a WAD file within the WAD file
				nestedmap = true;
				nestedmarker = foundmarker;
				nestedtype = innertype;
			}
			else
			{
				// Copy the map lumps to the temp file
				General.WriteLogLine("Copying map lumps to temporary file...");
				CopyLumpsByType(mapwad, options.CurrentName, tempwad, TEMP_MAP_HEADER,
								true, true, true, true);
			}
			
			// Close the map file
			mapwad.Dispose();

			// Read the map from temp file
			map.BeginAddRemove();
			General.WriteLogLine("Initializing map format interface " + config.FormatInterface + "...");
			io = MapSetIO.Create(config.FormatInterface, tempwad, this);
			General.WriteLogLine("Reading map data structures from file...");
            try { map = io.Read(map, TEMP_MAP_HEADER); }
            catch(Exception e)
            {
                General.ErrorLogger.Add(ErrorType.Error, "Unable to read the map data structures with the specified configuration. " + e.GetType().Name + ": " + e.Message);
                General.ShowErrorMessage("Unable to read the map data structures with the specified configuration.\n" + e.Message, MessageBoxButtons.OK);
                return false;
            }
			map.EndAddRemove();

            // Load data manager
            // villsa - load resources before loading map
            // texture hash table needs to be initialized first
            General.WriteLogLine("Loading data resources...");
            data = new DataManager();
            maplocation = new DataLocation(DataLocation.RESOURCE_WAD, filepathname, false, false, false);
            data.Load(configinfo.Resources, options.Resources, maplocation);

			// Remove unused sectors
			map.RemoveUnusedSectors(true);
			
			// Update structures
			options.ApplyGridSettings();
			map.UpdateConfiguration();
			map.SnapAllToAccuracy();
			map.Update();
			thingsfilter.Update();
			
			// Bind any methods
			General.Actions.BindMethods(this);

			// Set defaults
			this.visualcamera = new VisualCamera();
			General.Editing.ChangeMode(configinfo.StartMode);
			renderer2d.SetViewMode((ViewMode)General.Settings.DefaultViewMode);
			General.Settings.SetDefaultThingFlags(config.DefaultThingFlags);

			// Center map in screen
			if(General.Editing.Mode is ClassicMode) (General.Editing.Mode as ClassicMode).CenterInScreen();
			
			// Success
			this.changed = false;
			General.WriteLogLine("Map loading done");
			General.MainWindow.UpdateMapChangedStatus();
			return true;
		}
		
		#endregion

		#region ================== Save

		// Initializes for an existing map
		internal bool SaveMap(string newfilepathname, SavePurpose purpose)
		{
			MapSet outputset;
			string nodebuildername, settingsfile;
			StatusInfo oldstatus;
			WAD targetwad;
			int index;
			bool includenodes = false;
			string origmapname;
			string nestedinnerfile = null;
			bool success = true;
			
			General.WriteLogLine("Saving map to file: " + newfilepathname);
			
			// Scripts changed?
			bool localscriptschanged = CheckScriptChanged();
			
			// If the scripts window is open, save the scripts first
			if(IsScriptsWindowOpen)
			{
				scriptwindow.Editor.ImplicitSave();
				scriptwindow.Editor.WriteOpenTabToConfiguration();
			}
			
			// Only recompile scripts when the scripts have changed
			// (not when only the map changed)
			if(localscriptschanged)
			{
				if(!CompileScriptLumps())
				{
					// Compiler failure
					if(errors.Count > 0)
						General.ShowErrorMessage("Error while compiling scripts: " + errors[0].description, MessageBoxButtons.OK);
					else
						General.ShowErrorMessage("Unknown compiler error while compiling scripts!", MessageBoxButtons.OK);
				}
				else if(errors.Count > 0 && !IsScriptsWindowOpen && purpose != SavePurpose.Testing)
				{
					// Saving the map is still allowed so the script edits are not
					// lost, but make it clear that compilation did not succeed.
					General.ShowWarningMessage("Scripts could not be compiled: " + errors[0].description +
						"\n\nThe map can still be saved. Open the script editor to review the compilation errors.", MessageBoxButtons.OK);
				}
			}

			// Show script window if there are any errors and we are going to test the map
			// and always update the errors on the scripts window.
			if((errors.Count > 0) && (scriptwindow == null) && (purpose == SavePurpose.Testing)) ShowScriptEditor();
			if(scriptwindow != null) scriptwindow.Editor.ShowErrors(errors);
			
			// Ordinary maps rebuild when geometry changes. Enhanced maps rebuild
			// from their editable snapshot even if there were no geometry edits.
			if(changed || io is Doom64EnhancedMapSetIO)
			{
				// Make a copy of the map data
				outputset = map.Clone();

				// Do we need sidedefs compression?
				if(map.Sidedefs.Count > io.MaxSidedefs)
				{
					// Enhanced maps must keep their editable sidedefs; the nodebuilder
                    // may optimize the compiled copy instead.
                    if(io is Doom64EnhancedMapSetIO)
                    {
                        outputset.Dispose();
                        General.ShowErrorMessage("Unable to save: editable sidedefs exceed the native map format limit.", MessageBoxButtons.OK);
                        return false;
                    }
                    // Compress sidedefs
                    oldstatus = General.MainWindow.Status;
					General.MainWindow.DisplayStatus(StatusType.Busy, "Compressing sidedefs...");
					outputset.CompressSidedefs();
					General.MainWindow.DisplayStatus(oldstatus);
					
					// Check if it still doesnt fit
					if(outputset.Sidedefs.Count > io.MaxSidedefs)
					{
						// Problem! Can't save the map like this!
						General.ShowErrorMessage("Unable to save the map: There are too many unique sidedefs!", MessageBoxButtons.OK);
						return false;
					}
				}

				// Check things
				if(map.Things.Count > io.MaxThings)
				{
					General.ShowErrorMessage("Unable to save the map: There are too many things!", MessageBoxButtons.OK);
					return false;
				}

				// Check sectors
				if(map.Sectors.Count > io.MaxSectors)
				{
					General.ShowErrorMessage("Unable to save the map: There are too many sectors!", MessageBoxButtons.OK);
					return false;
				}

				// Check linedefs
				if(map.Linedefs.Count > io.MaxLinedefs)
				{
					General.ShowErrorMessage("Unable to save the map: There are too many linedefs!", MessageBoxButtons.OK);
					return false;
				}

				// Check vertices
				if(map.Vertices.Count > io.MaxVertices)
				{
					General.ShowErrorMessage("Unable to save the map: There are too many vertices!", MessageBoxButtons.OK);
					return false;
				}
				
				// TODO: Check for more limitations
				
				// Write to temporary file
				General.WriteLogLine("Writing map data structures to file...");
				index = tempwad.FindLumpIndex(TEMP_MAP_HEADER);
				if(index == -1) index = 0;
				try { io.Write(outputset, TEMP_MAP_HEADER, index); }
                catch(InvalidDataException e)
                {
                    General.ShowErrorMessage(e.Message, MessageBoxButtons.OK);
                    return false;
                }
                finally { outputset.Dispose(); }
				
				// Get the corresponding nodebuilder
				nodebuildername = (purpose == SavePurpose.Testing) ? configinfo.NodebuilderTest : configinfo.NodebuilderSave;

				// Build the nodes
				oldstatus = General.MainWindow.Status;
				General.MainWindow.DisplayStatus(StatusType.Busy, "Building map nodes...");
				if(!string.IsNullOrEmpty(nodebuildername))
					includenodes = BuildNodes(nodebuildername, true);
				else
					includenodes = false;
				General.MainWindow.DisplayStatus(oldstatus);
			}
			else
			{
				// Check if we have nodebuilder lumps
				includenodes = VerifyNodebuilderLumps(tempwad, TEMP_MAP_HEADER);
			}
			
			// Testing requires a compiled map. On a normal save, preserve the
            // authoring source even if a nodebuilder is unconfigured or fails.
            if(io is Doom64EnhancedMapSetIO && !includenodes)
            {
                if(purpose == SavePurpose.Testing)
                {
                    General.ShowErrorMessage("Cannot test an uncompiled Doom 64 Enhanced map. Configure BSP64 Enhanced and rebuild nodes.", MessageBoxButtons.OK);
                    return false;
                }
                General.ShowWarningMessage("Saving editable Doom 64 Enhanced source without nodes. Rebuild with BSP64 Enhanced before playing.", MessageBoxButtons.OK);
            }

            // Suspend data resources
            data.Suspend();

			// Determine original map name
			origmapname = (options.PreviousName != "") ? options.PreviousName : options.CurrentName;
			
			try
			{
				// Backup existing file, if any
				if(File.Exists(newfilepathname))
				{
					if(File.Exists(newfilepathname + ".backup3")) File.Delete(newfilepathname + ".backup3");
					if(File.Exists(newfilepathname + ".backup2")) File.Move(newfilepathname + ".backup2", newfilepathname + ".backup3");
					if(File.Exists(newfilepathname + ".backup1")) File.Move(newfilepathname + ".backup1", newfilepathname + ".backup2");
					File.Copy(newfilepathname, newfilepathname + ".backup1");
				}
				
				// Except when saving INTO another file,
				// kill the target file if it is different from source file
				if((purpose != SavePurpose.IntoFile) && (newfilepathname != filepathname))
				{
					// Kill target file
					if(File.Exists(newfilepathname)) File.Delete(newfilepathname);

					// Kill .dbs settings file
					settingsfile = newfilepathname.Substring(0, newfilepathname.Length - 4) + ".dbs";
					if(File.Exists(settingsfile)) File.Delete(settingsfile);
				}

				// On Save AS we have to copy the previous file to the new file
				if((purpose == SavePurpose.AsNewFile) && (filepathname != ""))
				{
					// Copy if original file still exists
					if(File.Exists(filepathname)) File.Copy(filepathname, newfilepathname, true);
				}
				
				// Nested maps are first built as a separate WAD file, which is then
				// stored as a lump in the target file after the map lumps are copied
				if(nestedmap)
				{
					nestedinnerfile = General.MakeTempFilename(temppath);
					targetwad = new WAD(nestedinnerfile);
				}
				// If the target file exists, we need to rebuild it
				else if(File.Exists(newfilepathname))
				{
					// Move the target file aside
					string origwadfile = newfilepathname + ".temp";
					File.Move(newfilepathname, origwadfile);

					// Open original file
					WAD origwad = new WAD(origwadfile, true);
					
					// Create new target file
					targetwad = new WAD(newfilepathname);

					// Copy all lumps, except the original map
					CopyAllLumpsExceptMap(origwad, targetwad, origmapname);
					
					// Close original file and delete it
					origwad.Dispose();
					File.Delete(origwadfile);
				}
				else
				{
					// Create new target file
					targetwad = new WAD(newfilepathname);
				}
			}
			catch(IOException)
			{
				General.ShowErrorMessage("IO Error while writing target file: " + newfilepathname + ". Please make sure the location is accessible and not in use by another program.", MessageBoxButtons.OK);
				data.Resume();
				General.WriteLogLine("Map saving failed");
				return false;
			}
			catch(UnauthorizedAccessException)
			{
				General.ShowErrorMessage("Error while accessing target file: " + newfilepathname + ". Please make sure the location is accessible and not in use by another program.", MessageBoxButtons.OK);
				data.Resume();
				General.WriteLogLine("Map saving failed");
				return false;
			}
			
			// Copy map lumps to target file
			CopyLumpsByType(tempwad, TEMP_MAP_HEADER, targetwad, nestedmap ? nestedmarker : origmapname, true, true, includenodes, true);

			// Store the edited global script lumps in the target file
			// (nested maps keep their lumps in an inner WAD, so those go into the outer file below)
			if(!nestedmap) WriteGlobalLumps(targetwad);

			// Nested map? Then store the map WAD as a lump in the target file
			if(nestedmap)
			{
				General.WriteLogLine("Writing map " + options.CurrentName + " as a WAD file within the WAD file...");
				try
				{
					// Build the nested WAD and close the temporary file
					targetwad.Flush();
					byte[] nesteddata = NestedWad.Serialize(targetwad, nestedtype);
					targetwad.Dispose();
					try { File.Delete(nestedinnerfile); } catch(Exception) { }

					// Replace (and rename, if needed) the map lump in the target file
					NestedWad.WriteMapLump(newfilepathname, origmapname, options.CurrentName, nesteddata, nestedtype);
					options.PreviousName = "";

					// Store the edited global script lumps in the outer file
					if(globallumps.Count > 0) NestedWad.WriteTopLevelLumps(newfilepathname, globallumps);
				}
				catch(Exception e)
				{
					try { targetwad.Dispose(); } catch(Exception) { }
					try { File.Delete(nestedinnerfile); } catch(Exception) { }
					General.WriteLogLine(e.GetType().Name + " while writing nested map WAD: " + e.Message);
					General.ShowErrorMessage("Error while writing the map to target file: " + newfilepathname + ".\n" + e.Message, MessageBoxButtons.OK);
					data.Resume();
					General.WriteLogLine("Map saving failed");
					return false;
				}
			}
			// Was the map lump name renamed?
			else if((options.PreviousName != options.CurrentName) &&
			   (options.PreviousName != ""))
			{
				General.WriteLogLine("Renaming map lump name from " + options.PreviousName + " to " + options.CurrentName);
				
				// Find the map header in target
				index = targetwad.FindLumpIndex(options.PreviousName);
				if(index > -1)
				{
					// Rename the map lump name
					targetwad.Lumps[index].Rename(options.CurrentName);
					options.PreviousName = "";
				}
				else
				{
					// Houston, we've got a problem!
					General.ShowErrorMessage("Error renaming map lump name: the original map lump could not be found!", MessageBoxButtons.OK);
					options.CurrentName = options.PreviousName;
					options.PreviousName = "";
				}
			}

			// Done with the target file
			if(!nestedmap) targetwad.Dispose();

			// Resume data resources
			data.Resume();
			
			// Not saved for testing purpose?
			if(purpose != SavePurpose.Testing)
			{
				// We just wrote the file ourselves, so this is not an outside change
				data.UpdateResourceStamps();

				// Saved in a different file?
				if(newfilepathname != filepathname)
				{
					// Keep new filename
					filepathname = newfilepathname;
					filetitle = Path.GetFileName(filepathname);

					// Reload resources
					ReloadResources();
				}

				try
				{
					// Open or create the map settings
					settingsfile = newfilepathname.Substring(0, newfilepathname.Length - 4) + ".dbs";
					options.WriteConfiguration(settingsfile);
				}
				catch(Exception e)
				{
					// Warning only
					General.ErrorLogger.Add(ErrorType.Warning, "Could not write the map settings configuration file. " + e.GetType().Name + ": " + e.Message);
				}
				
				// Changes saved
				changed = false;
				scriptschanged = false;
			}
			
			// Success!
			General.WriteLogLine("Map saving done");
			General.MainWindow.UpdateMapChangedStatus();
			return success;
		}
		
		#endregion

		#region ================== Nodebuild

		// This builds the nodes in the temproary file with the given configuration name
        // Compile an isolated snapshot for static rendering analysis, without saving the map.
        public Dictionary<string, byte[]> BuildVisgeoSnapshot()
        {
            NodebuilderInfo builder = General.GetNodebuilderByName(configinfo.NodebuilderTest);
            if(builder == null) throw new InvalidOperationException("Configure a test nodebuilder first.");
            using(Compiler compiler = builder.CreateCompiler())
            {
                string input = General.MakeTempFilename(compiler.Location);
                WAD wad = new WAD(input);
                MapSet copy = map.Clone();
                try
                {
                    wad.Insert(TEMP_MAP_HEADER, 0, 0);
                    CreateRequiredLumps(wad, TEMP_MAP_HEADER);
                    MapSetIO.Create(config.FormatInterface, wad, this).Write(copy, TEMP_MAP_HEADER, 0);
                    // Match the normal nodebuilder input layout and marker.
                    WAD build = new WAD(input + ".build");
                    try { CopyLumpsByType(wad, TEMP_MAP_HEADER, build, BUILD_MAP_HEADER, true, false, false, true); }
                    finally { build.Dispose(); }
                }
                finally { copy.Dispose(); wad.Dispose(); }
                File.Delete(input);
                File.Move(input + ".build", input);
                string output = builder.HasSpecialOutputFile ? General.MakeTempFilename(compiler.Location) : input;
                compiler.Parameters = builder.Parameters;
                compiler.InputFile = Path.GetFileName(input);
                compiler.OutputFile = Path.GetFileName(output);
                compiler.SourceFile = input;
                compiler.WorkingDirectory = compiler.Location;
                if(!compiler.Run() || !File.Exists(output))
                    throw new InvalidOperationException("Visible Geometry nodebuilding failed. Check the nodebuilder log.");
                wad = new WAD(output, true);
                try
                {
                    Dictionary<string, byte[]> result = new Dictionary<string, byte[]>();
                    foreach(string name in new string[] { "VERTEXES", "LINEDEFS", "SIDEDEFS", "SECTORS", "SEGS", "SSECTORS", "NODES", "LEAFS" })
                    {
                        Lump lump = wad.FindLump(name);
                        if(lump == null) throw new InvalidDataException("Missing " + name);
                        lump.Stream.Seek(0, SeekOrigin.Begin);
                        result.Add(name, lump.Stream.ReadAllBytes());
                    }
                    return result;
                }
                finally { wad.Dispose(); }
            }
        }

        // Explorer snapshots are independent of the normal save/test WAD.
        private byte[] explorerInput;
        private NodebuilderInfo explorerBuilder;
        private string explorerParameters;
        private Dictionary<string, byte[]> explorerLumps;

        // Call on the editor thread. Force rebuild bypasses the shared cache.
        // Missing lumps are omitted; each explorer validates its own format.
        public Dictionary<string, byte[]> BuildExplorerSnapshot(bool force)
        {
            NodebuilderInfo builder = General.GetNodebuilderByName(configinfo.NodebuilderSave);
            if(builder == null) throw new InvalidOperationException("Configure a saving nodebuilder first.");
            if(io is Doom64EnhancedMapSetIO &&
                (!builder.HasSpecialOutputFile || builder.Compiler.Name != "BSP64Enhanced"))
                throw new InvalidOperationException("Select BSP64 Enhanced (Enhanced maps) for reversible compilation.");
            StatusInfo oldstatus = General.MainWindow.Status;
            General.MainWindow.DisplayStatus(StatusType.Busy, "Building explorer nodes...");
            try
            {
                using(Compiler compiler = builder.CreateCompiler())
                {
                    string input = General.MakeTempFilename(compiler.Location);
                    string staging = input + ".snapshot";
                    MapSet copy = map.Clone();
                    try
                    {
                        if(copy.Sidedefs.Count > io.MaxSidedefs && !(io is Doom64EnhancedMapSetIO)) copy.CompressSidedefs();
                        if(copy.Sidedefs.Count > io.MaxSidedefs || copy.Things.Count > io.MaxThings ||
                           copy.Sectors.Count > io.MaxSectors || copy.Linedefs.Count > io.MaxLinedefs ||
                           copy.Vertices.Count > io.MaxVertices)
                            throw new InvalidOperationException("Map exceeds format limits.");
                        WAD wad = new WAD(staging);
                        try
                        {
                            wad.Insert(TEMP_MAP_HEADER, 0, 0);
                            CreateRequiredLumps(wad, TEMP_MAP_HEADER);
                            MapSetIO.Create(config.FormatInterface, wad, this).Write(copy, TEMP_MAP_HEADER, 0);
                            WAD build = new WAD(input);
                            try { CopyLumpsByType(wad, TEMP_MAP_HEADER, build, BUILD_MAP_HEADER, true, false, false, true); }
                            finally { build.Dispose(); }
                        }
                        finally { wad.Dispose(); }
                    }
                    finally { copy.Dispose(); }

                    byte[] inputBytes = File.ReadAllBytes(input);
                    if(!force && explorerLumps != null && explorerBuilder == builder &&
                       explorerParameters == builder.Parameters && SameExplorerInput(inputBytes, explorerInput))
                        return CopyExplorerLumps(explorerLumps);

                    // Reserve the output only after the input actually exists.
                    // MakeTempFilename checks the filesystem, not earlier calls.
                    string output = builder.HasSpecialOutputFile ? General.MakeTempFilename(compiler.Location) : input;
                    Dictionary<string, byte[]> authoring = null;
                    if(io is Doom64EnhancedMapSetIO)
                    {
                        WAD original = new WAD(input, true);
                        try
                        {
                            byte[] metadata = Doom64EnhancedMapSetIO.ReadLump(original, "ENHANCED");
                            if(metadata != null)
                            {
                                authoring = new Dictionary<string, byte[]>();
                                foreach(string name in new string[] { "VERTEXES", "LINEDEFS", "SIDEDEFS", "SECTORS", "ENHANCED" })
                                    authoring.Add(name, Doom64EnhancedMapSetIO.ReadLump(original, name));
                            }
                        }
                        finally { original.Dispose(); }
                    }
                    compiler.Parameters = builder.Parameters;
                    compiler.InputFile = Path.GetFileName(input);
                    compiler.OutputFile = Path.GetFileName(output);
                    compiler.SourceFile = input;
                    compiler.WorkingDirectory = compiler.Location;
                    if(!compiler.Run() || !File.Exists(output))
                        throw new InvalidOperationException("Explorer nodebuilding failed. Check the nodebuilder log.");

                    Dictionary<string, byte[]> result = new Dictionary<string, byte[]>();
                    WAD built = new WAD(output, true);
                    try
                    {
                        if(authoring != null)
                        {
                            Dictionary<string, byte[]> baked = new Dictionary<string, byte[]>();
                            foreach(string name in EnhancedMapData.CheckedNames)
                                baked.Add(name, Doom64EnhancedMapSetIO.ReadLump(built, name));
                            result = EnhancedMapData.ProjectExplorerTables(
                                Doom64EnhancedMapSetIO.ReadLump(built, "ENHANCED"), baked, authoring);
                        }
                        else
                        {
                            foreach(string name in new string[] { "BLOCKMAP", "REJECT", "LINEDEFS", "SECTORS", "SIDEDEFS", "VERTEXES" })
                            {
                                byte[] bytes = Doom64EnhancedMapSetIO.ReadLump(built, name);
                                if(bytes != null) result.Add(name, bytes);
                            }
                        }
                    }
                    finally { built.Dispose(); }
                    if(!result.ContainsKey("BLOCKMAP") && !result.ContainsKey("REJECT"))
                        throw new InvalidDataException("The nodebuilder produced neither BLOCKMAP nor REJECT.");
                    explorerInput = inputBytes;
                    explorerBuilder = builder;
                    explorerParameters = builder.Parameters;
                    explorerLumps = result;
                    return CopyExplorerLumps(result);
                }
            }
            finally { General.MainWindow.DisplayStatus(oldstatus); }
        }

        private static bool SameExplorerInput(byte[] a, byte[] b)
        {
            if(a == null || b == null) return a == b;
            if(a.Length != b.Length) return false;
            for(int i = 0; i < a.Length; i++) if(a[i] != b[i]) return false;
            return true;
        }

        private static Dictionary<string, byte[]> CopyExplorerLumps(Dictionary<string, byte[]> source)
        {
            Dictionary<string, byte[]> result = new Dictionary<string, byte[]>();
            foreach(KeyValuePair<string, byte[]> lump in source)
                result.Add(lump.Key, (byte[])lump.Value.Clone());
            return result;
        }

		private bool BuildNodes(string nodebuildername, bool failaswarning)
		{
			NodebuilderInfo nodebuilder;
			string tempfile1, tempfile2, sourcefile;
			bool lumpscomplete = false;
			WAD buildwad;

			// Find the nodebuilder
			nodebuilder = General.GetNodebuilderByName(nodebuildername);
			if(nodebuilder == null)
			{
				// Problem! Can't find that nodebuilder!
				General.ShowWarningMessage("Unable to build the nodes: The configured nodebuilder cannot be found.\nPlease check your game configuration settings!", MessageBoxButtons.OK);
				return false;
			}
            else if(io is Doom64EnhancedMapSetIO &&
                (!nodebuilder.HasSpecialOutputFile || nodebuilder.Compiler.Name != "BSP64Enhanced"))
            {
                General.ShowWarningMessage("Select BSP64 Enhanced (Enhanced maps) for reversible compilation.", MessageBoxButtons.OK);
                return false;
            }
			else
			{
                byte[] author = io is Doom64EnhancedMapSetIO ?
                    Doom64EnhancedMapSetIO.ReadLump(tempwad, "ENHANCED") : null;
				// Create the compiler interface that will run the nodebuilder
				// This automatically creates a temporary directory for us
				Compiler compiler = nodebuilder.CreateCompiler();
				
				// Make temporary filename
				tempfile1 = General.MakeTempFilename(compiler.Location);

				// Make the temporary WAD file
				General.WriteLogLine("Creating temporary build file: " + tempfile1);
				#if DEBUG
					buildwad = new WAD(tempfile1);
				#else
					try { buildwad = new WAD(tempfile1); }
					catch(Exception e)
					{
						General.ShowErrorMessage("Error while creating a temporary wad file:\n" + e.GetType().Name + ": " + e.Message, MessageBoxButtons.OK);
						return false;
					}
				#endif
				
				// Determine source file
				if(filepathname.Length > 0)
					sourcefile = filepathname;
				else
					sourcefile = tempwad.Filename;

				// Copy lumps to buildwad
				General.WriteLogLine("Copying map lumps to temporary build file...");
				CopyLumpsByType(tempwad, TEMP_MAP_HEADER, buildwad, BUILD_MAP_HEADER, true, false, false, true);
				
				// Close buildwad
				buildwad.Dispose();
				
				// Does the nodebuilder require an output file?
				if(nodebuilder.HasSpecialOutputFile)
				{
					// Make a temporary output file for the nodebuilder
					tempfile2 = General.MakeTempFilename(compiler.Location);
					General.WriteLogLine("Temporary output file: " + tempfile2);
				}
				else
				{
					// Output file is same as input file
					tempfile2 = tempfile1;
				}
				
				// Run the nodebuilder
				compiler.Parameters = nodebuilder.Parameters;
				compiler.InputFile = Path.GetFileName(tempfile1);
				compiler.OutputFile = Path.GetFileName(tempfile2);
				compiler.SourceFile = sourcefile;
				compiler.WorkingDirectory = Path.GetDirectoryName(tempfile1);
				if(compiler.Run())
				{
					// Open the output file
					try { buildwad = new WAD(tempfile2); }
					catch(Exception e)
					{
						General.WriteLogLine(e.GetType().Name + " while reading build wad file: " + e.Message);
						buildwad = null;
					}
					
					if(buildwad != null)
					{
						// Output lumps complete?
						lumpscomplete = VerifyNodebuilderLumps(buildwad, BUILD_MAP_HEADER);
                        if(lumpscomplete && io is Doom64EnhancedMapSetIO)
                        {
                            try
                            {
                                byte[] metadata = Doom64EnhancedMapSetIO.ReadLump(buildwad, "ENHANCED");
                                if(author != null)
                                {
                                    Dictionary<string, byte[]> recovered = Doom64EnhancedMapSetIO.ReadRecovery(buildwad, metadata);
                                    if(!SameExplorerInput(author, recovered["ENHANCED"]))
                                        throw new InvalidDataException("ENHANCED: compiler returned different authoring metadata.");
                                    // Confirm the returned snapshots are the ones just authored,
                                    // not a valid but unrelated recovery envelope.
                                    foreach(string name in new string[] { "VERTEXES", "LINEDEFS", "SIDEDEFS", "SECTORS" })
                                        if(!SameExplorerInput(Doom64EnhancedMapSetIO.ReadLump(tempwad, name), recovered[name]))
                                            throw new InvalidDataException("ENHANCED: compiler returned different source " + name + ".");
                                }
                                else if(metadata != null)
                                    throw new InvalidDataException("ENHANCED: unexpected generated metadata.");
                            }
                            catch(InvalidDataException e)
                            {
                                lumpscomplete = false;
                                General.ErrorLogger.Add(ErrorType.Error, e.Message);
                                General.WriteLogLine(e.Message);
                            }
                        }
					}
					
					if(lumpscomplete)
					{
						// Copy nodebuilder lumps to temp file
						General.WriteLogLine("Copying nodebuilder lumps to temporary file...");
						CopyLumpsByType(buildwad, BUILD_MAP_HEADER, tempwad, TEMP_MAP_HEADER, false, false, true, false);
					}
					else
					{
						// Nodebuilder did not build the lumps!
						if(failaswarning)
							General.ShowWarningMessage("Unable to build the nodes: The nodebuilder failed to build the expected data structures.\nThe map will be saved without the nodes.", MessageBoxButtons.OK);
						else
							General.ShowErrorMessage("Unable to build the nodes: The nodebuilder failed to build the expected data structures.", MessageBoxButtons.OK);
					}
					
					// Done with the build wad
					if(buildwad != null) buildwad.Dispose();
				}
				
				// Clean up
				compiler.Dispose();
				
				// Return result
				return lumpscomplete;
			}
		}

		// This verifies if the nodebuilder lumps exist in a WAD file
		private bool VerifyNodebuilderLumps(WAD wad, string mapheader)
		{
			bool lumpscomplete = false;
			
			// Find the map header in source
			int srcindex = wad.FindLumpIndex(mapheader);
			if(srcindex > -1)
			{
				// Go for all the map lump names
				lumpscomplete = true;
				foreach(DictionaryEntry ml in config.MapLumpNames)
				{
					// Read lump settings from map config
					bool lumpnodebuild = config.ReadSetting("maplumpnames." + ml.Key + ".nodebuild", false);
					bool lumpallowempty = config.ReadSetting("maplumpnames." + ml.Key + ".allowempty", false);

					// Check if this lump should exist
					if(lumpnodebuild && !lumpallowempty)
					{
						// Find the lump in the source
						if(wad.FindLump(ml.Key.ToString(), srcindex, srcindex + config.MapLumpNames.Count + 2) == null)
						{
							// Missing a lump!
							lumpscomplete = false;
							break;
						}
					}
				}
			}

			return lumpscomplete;
		}

        #endregion

        #region ================== Lumps

        // This returns a copy of the requested lump stream data
        // This is copied from the temp wad file and returns null when the lump is not found
        public MemoryStream GetLumpData(string lumpname)
        {
			Lump l = tempwad.FindLump(lumpname);
			if(l != null)
			{
				l.Stream.Seek(0, SeekOrigin.Begin);
				return new MemoryStream(l.Stream.ReadAllBytes());
			}
			else
			{
				return null;
			}
		}

        // This writes a copy of the data to a lump in the temp file
        public void SetLumpData(string lumpname, MemoryStream data)
        {
			int insertindex = tempwad.Lumps.Count;
			
			// Remove the lump if it already exists
			int li = tempwad.FindLumpIndex(lumpname);
			if(li > -1)
			{
				insertindex = li;
				tempwad.RemoveAt(li);
			}
			
			// Insert new lump
			Lump l = tempwad.Insert(lumpname, insertindex, (int)data.Length);
			l.Stream.Seek(0, SeekOrigin.Begin);
			data.WriteTo(l.Stream);
		}

		// This returns the data of a global script lump (ANIMDEFS, MAPINFO or SKYDEFS) for editing.
		// The data comes from the first of these that has it:
		//  1. Changes made in this editing session that are not in the PWAD yet
		//  2. The lump in the PWAD (the map file) on disk
		//  3. The last loaded resource that has the lump
		// 'source' tells where the data came from. Returns null when the lump does not exist anywhere.
		internal byte[] GetGlobalLumpData(string lumpname, out string source)
		{
			lumpname = lumpname.ToUpperInvariant();
			source = null;

			// Edited in this session?
			byte[] edited;
			if(globallumps.TryGetValue(lumpname, out edited))
			{
				source = (edited == null) ? "removed from the PWAD" : "edited, not yet saved";
				return (edited == null) ? new byte[0] : (byte[])edited.Clone();
			}

			// In the PWAD?
			if(filepathname.Length > 0)
			{
				byte[] pwaddata = NestedWad.ReadTopLevelLump(filepathname, lumpname);
				if(pwaddata != null)
				{
					source = "PWAD";
					return pwaddata;
				}
			}

			// In the last loaded resource? (The PWAD itself was checked above, and may be out of date in memory)
			try
			{
				Stream resdata = data.GetLumpData(lumpname, filepathname);
				if(resdata != null)
				{
					using(resdata)
					{
						resdata.Seek(0, SeekOrigin.Begin);
						byte[] bytes = new byte[(int)resdata.Length];
						int read = 0;
						while(read < bytes.Length)
						{
							int n = resdata.Read(bytes, read, bytes.Length - read);
							if(n <= 0) break;
							read += n;
						}
						source = "resources";
						return bytes;
					}
				}
			}
			catch(Exception e)
			{
				General.ErrorLogger.Add(ErrorType.Warning, "Cannot read " + lumpname + " from the resources.\n" + e.GetType().Name + ": " + e.Message);
			}

			return null;
		}

		// This returns true when the global script lump was edited in this editing session. The data is then the edited
		// data, or null when the lump was removed.
		internal bool TryGetEditedGlobalLump(string lumpname, out byte[] lumpdata)
		{
			return globallumps.TryGetValue(lumpname.ToUpperInvariant(), out lumpdata);
		}

		// This applies the changes that were made to global script lumps to the editor
		private void ApplyGlobalLumpChanges()
		{
			// The texture animations: use the edited ANIMDEFS and show the result in the 2D and 3D views
			if(animdefschanged)
			{
				animdefschanged = false;
				if(!isdisposed && (data != null))
				{
					try
					{
						General.WriteLogLine("Applying the changed ANIMDEFS...");
						data.ReloadAnimations();
					}
					catch(Exception e)
					{
						General.ErrorLogger.Add(ErrorType.Warning, "Could not apply the changed ANIMDEFS. " + e.GetType().Name + ": " + e.Message);
					}
					General.Interface.RedrawDisplay();
				}
			}
		}

		// This forgets the cached sky definitions, so they are read again from SKYDEFS the next time they are needed
		public void InvalidateSkyFlats()
		{
			skyflatnames = null; skydefinitionsdirty = true;
		}

        internal SkyDefs.Definition GetVisualSky()
        {
            if(FormatInterface == null || !FormatInterface.InDoom64Mode) return null;
            if(skydefinitionsdirty)
            {
                skydefinitionsdirty = false;
                try
                {
                    string source;
                    byte[] bytes = GetGlobalLumpData(LUMP_SKYDEFS, out source);
                    skydefinitions = SkyDefs.Parse(bytes == null ? "" : Encoding.ASCII.GetString(bytes).Replace('\0', ' '));
                    foreach(string error in SkyDefs.LastErrors) General.WriteLogLine("SKYDEFS: " + error);
                }
                catch(Exception e) { General.WriteLogLine("Invalid SKYDEFS: " + e.Message); }
            }
            if(skydefinitions == null) return null;
            Sector last = null;
            foreach(Sector sector in map.Sectors)
                if((last == null || sector.Index > last.Index) && IsSkyFlat(sector.CeilTexture)) last = sector;
            if(last == null) return null;
            SkyDefs.Definition def;
            return skydefinitions.TryGetValue(last.CeilTexture, out def) ? def : null;
        }

		// This returns true when the flat is a sky in Doom 64: the engine never draws it as a floor or ceiling plane,
		// and does not draw upper walls against a ceiling that uses it. Stock F_SKY* flats and the skies
		// defined in SKYDEFS are skies. Always false for other game formats.
		public bool IsSkyFlat(string flatname)
		{
			if(string.IsNullOrEmpty(flatname) || (flatname[0] == '-')) return false;
			if((FormatInterface == null) || !FormatInterface.InDoom64Mode) return false;
			if(SkyDefs.IsStockSky(flatname)) return true;

			if(skyflatnames == null)
			{
				HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
				try
				{
					string source;
					byte[] data = GetGlobalLumpData(LUMP_SKYDEFS, out source);
					if(data != null)
					{
						string text = Encoding.ASCII.GetString(data).Replace('\0', ' ');
						foreach(string name in SkyDefs.ParseNames(text)) names.Add(name);
					}
				}
				catch(Exception e)
				{
					General.WriteLogLine("Unable to read the sky definitions: " + e.Message);
				}
				skyflatnames = names;
			}
			return skyflatnames.Contains(flatname);
		}

		// This stores edited data for a global script lump. The lump is written to the PWAD when the map is saved.
		// When the data is null or empty, the lump is removed from the PWAD instead, so that the
		// engine uses its own version again.
		internal void SetGlobalLumpData(string lumpname, byte[] lumpdata)
		{
			lumpname = lumpname.ToUpperInvariant();
			if((lumpdata != null) && (lumpdata.Length == 0)) lumpdata = null;
			globallumps[lumpname] = lumpdata;
			if(lumpname == LUMP_ANIMDEFS) animdefschanged = true;
			if(lumpname == LUMP_SKYDEFS) InvalidateSkyFlats();
			
			// The scripts changed, but not the map itself (so nodes do not need to be rebuilt)
			scriptschanged = true;
			General.MainWindow.UpdateMapChangedStatus();
		}

		// This writes the edited global script lumps into a WAD file
		private void WriteGlobalLumps(WAD target)
		{
			foreach(KeyValuePair<string, byte[]> kv in globallumps)
			{
				// Remove the existing lump(s)
				int index;
				int insertindex = target.Lumps.Count;
				while((index = target.FindLumpIndex(kv.Key)) > -1)
				{
					insertindex = index;
					target.RemoveAt(index);
				}

				// Insert the new data (at the same position as the old lump, or at the end)
				if(kv.Value != null)
				{
					General.WriteLogLine("Writing global script lump " + kv.Key + " to the target file.");
					Lump l = target.Insert(kv.Key, insertindex, kv.Value.Length);
					l.Stream.Seek(0, SeekOrigin.Begin);
					l.Stream.Write(kv.Value, 0, kv.Value.Length);
				}
			}
		}

        // This checks if the specified lump exists in the temp file
        public bool LumpExists(string lumpname)
        {
            return (tempwad.FindLumpIndex(lumpname) > -1);
        }

        // This creates empty lumps for those required
        private void CreateRequiredLumps(WAD target, string mapname)
		{
			int headerindex, insertindex, targetindex;
			string lumpname;
			bool lumprequired;
			
			// Find the map header in target
			headerindex = target.FindLumpIndex(mapname);
			if(headerindex == -1)
			{
				// If this header doesnt exists in the target
				// then insert at the end of the target
				headerindex = target.Lumps.Count;
			}

			// Begin inserting at target header index
			insertindex = headerindex;

			// Go for all the map lump names
			foreach(DictionaryEntry ml in config.MapLumpNames)
			{
				// Read lump settings from map config
				lumprequired = config.ReadSetting("maplumpnames." + ml.Key + ".required", false);

				// Check if this lump is required
				if(lumprequired)
				{
					// Get the lump name
					lumpname = ml.Key.ToString();
					if(lumpname == CONFIG_MAP_HEADER) lumpname = mapname;

					// Check if the lump is missing at the target
					targetindex = FindSpecificLump(target, lumpname, headerindex, mapname, config.MapLumpNames);
					if(targetindex == -1)
					{
						// Determine target index
						insertindex++;
						if(insertindex > target.Lumps.Count) insertindex = target.Lumps.Count;

						// Create new, emtpy lump
						General.WriteLogLine(lumpname + " is required! Created empty lump.");
						target.Insert(lumpname, insertindex, 0);
					}
					else
					{
						// Move insert index
						insertindex = targetindex;
					}
				}
			}
		}
		
		// This copies all lumps, except those of a specific map
		private void CopyAllLumpsExceptMap(WAD source, WAD target, string sourcemapname)
		{
			// Go for all lumps
			bool skipping = false;
			foreach(Lump srclump in source.Lumps)
			{
				// Check if we should stop skipping lumps here
				if(skipping && !config.MapLumpNames.Contains(srclump.Name))
				{
					// Stop skipping
					skipping = false;
				}
				
				// Check if we should start skipping lumps here
				if(!skipping && (srclump.Name == sourcemapname))
				{
					// We have encountered the map header, start skipping!
					skipping = true;
				}

				// Not skipping this lump?
				if(!skipping)
				{
					// Copy lump over!
					Lump tgtlump = target.Insert(srclump.Name, target.Lumps.Count, srclump.Length);
					srclump.CopyTo(tgtlump);
				}
			}
		}
		
		// This copies specific map lumps from one WAD to another
		private void CopyLumpsByType(WAD source, string sourcemapname,
									 WAD target, string targetmapname,
									 bool copyrequired, bool copyblindcopy,
									 bool copynodebuild, bool copyscript)
		{
			bool lumprequired, lumpblindcopy, lumpnodebuild;
			string lumpscript, srclumpname, tgtlumpname;
			int srcheaderindex, tgtheaderindex, targetindex, sourceindex, lumpindex;
			Lump lump, newlump;
			
			// Find the map header in target
			tgtheaderindex = target.FindLumpIndex(targetmapname);
			if(tgtheaderindex == -1)
			{
				// If this header doesnt exists in the target
				// then insert at the end of the target
				tgtheaderindex = target.Lumps.Count;
			}

			// Begin inserting at target header index
			targetindex = tgtheaderindex;
			
			// Find the map header in source
			srcheaderindex = source.FindLumpIndex(sourcemapname);
			if(srcheaderindex > -1)
			{
				// Copy the map header from source to target
				//newlump = target.Insert(targetmapname, tgtindex++, source.Lumps[srcindex].Length);
				//source.Lumps[srcindex].CopyTo(newlump);
				
				// Go for all the map lump names
				foreach(DictionaryEntry ml in config.MapLumpNames)
				{
					// Read lump settings from map config
					lumprequired = config.ReadSetting("maplumpnames." + ml.Key + ".required", false);
					lumpblindcopy = config.ReadSetting("maplumpnames." + ml.Key + ".blindcopy", false);
					lumpnodebuild = config.ReadSetting("maplumpnames." + ml.Key + ".nodebuild", false);
					lumpscript = config.ReadSetting("maplumpnames." + ml.Key + ".script", "");

					// Check if this lump should be copied
					if((lumprequired && copyrequired) || (lumpblindcopy && copyblindcopy) ||
					   (lumpnodebuild && copynodebuild) || ((lumpscript.Length != 0) && copyscript) ||
                       (copyrequired && ml.Key.ToString() == "ENHANCED" &&
                        config.FormatInterface == "Doom64EnhancedMapSetIO"))
					{
						// Get the lump name
						srclumpname = ml.Key.ToString();
						tgtlumpname = ml.Key.ToString();
						if(srclumpname == CONFIG_MAP_HEADER) srclumpname = sourcemapname;
						if(tgtlumpname == CONFIG_MAP_HEADER) tgtlumpname = targetmapname;
						
						// Find the lump in the source
						sourceindex = FindSpecificLump(source, srclumpname, srcheaderindex, sourcemapname, config.MapLumpNames);
						if(sourceindex > -1)
						{
							// Remove lump at target
							lumpindex = RemoveSpecificLump(target, tgtlumpname, tgtheaderindex, targetmapname, config.MapLumpNames);

							// Determine target index
							// When original lump was found and removed then insert at that position
							// otherwise insert after last insertion position
							if(lumpindex > -1) targetindex = lumpindex; else targetindex++;
							if(targetindex > target.Lumps.Count) targetindex = target.Lumps.Count;
							
							// Copy the lump to the target
							//General.WriteLogLine(srclumpname + " copying as " + tgtlumpname);
							lump = source.Lumps[sourceindex];
							newlump = target.Insert(tgtlumpname, targetindex, lump.Length);
							lump.CopyTo(newlump);
						}
						else
						{
							// We don't want to bother the user with this. There are a lot of lumps in
							// the game configs that are trivial and don't need to be found.
							if(lumprequired)
							{
								General.ErrorLogger.Add(ErrorType.Warning, ml.Key.ToString() + " (required lump) should be read but was not found in the WAD file.");
							}
						}
					}
				}
			}
		}
		
		// This finds a lump within the range of known lump names
		// Returns -1 when the lump cannot be found
		internal static int FindSpecificLump(WAD source, string lumpname, int mapheaderindex, string mapheadername, IDictionary maplumps)
		{
			// Use the configured map lump names to find the specific lump within range,
			// because when an unknown lump is met, this search must stop.

			// Go for all lumps in order to find the specified lump
			for(int i = 0; i < maplumps.Count + 1; i++)
			{
				// Still within bounds?
				if((mapheaderindex + i) < source.Lumps.Count)
				{
					// Check if this is a known lump name
					if(maplumps.Contains(source.Lumps[mapheaderindex + i].Name) ||
					   (maplumps.Contains(CONFIG_MAP_HEADER) && (source.Lumps[mapheaderindex + i].Name == mapheadername)))
					{
						// Is this the lump we are looking for?
						if(source.Lumps[mapheaderindex + i].Name == lumpname)
						{
							// Return this index
							return mapheaderindex + i;
						}
					}
					else
					{
						// Unknown lump hit, abort search
						break;
					}
				}
			}
			
			// Nothing found
			return -1;
		}
		
		// This removes a specific lump and returns the position where the lump was removed
		// Returns -1 when the lump could not be found
		internal static int RemoveSpecificLump(WAD source, string lumpname, int mapheaderindex, string mapheadername, IDictionary maplumps)
		{
			int lumpindex;
			
			// Find the specific lump index
			lumpindex = FindSpecificLump(source, lumpname, mapheaderindex, mapheadername, maplumps);
			if(lumpindex > -1)
			{
				// Remove this lump
				//General.WriteLogLine(lumpname + " removed");
				source.RemoveAt(lumpindex);
			}
			else
			{
				// Lump not found
				//General.ErrorLogger.Add(ErrorType.Warning, lumpname + " should be removed but was not found!");
			}
			
			// Return result
			return lumpindex;
		}
		
		#endregion

		#region ================== Selection Groups
		
		// This adds selection to a group
		private void AddSelectionToGroup(int groupindex)
		{
			General.Interface.SetCursor(Cursors.WaitCursor);
			
			// Make undo
			undoredo.CreateUndo("Assign to group " + groupindex);
			
			// Make selection
			map.AddSelectionToGroup(0x01 << groupindex);
			
			General.Interface.DisplayStatus(StatusType.Action, "Assigned selection to group " + groupindex);
			General.Interface.SetCursor(Cursors.Default);
		}
		
		// This selects a group
		private void SelectGroup(int groupindex)
		{
			// Select
			int groupmask = 0x01 << groupindex;
			map.SelectVerticesByGroup(groupmask);
			map.SelectLinedefsByGroup(groupmask);
			map.SelectSectorsByGroup(groupmask);
			map.SelectThingsByGroup(groupmask);
			
			// Redraw to show selection
			General.Interface.DisplayStatus(StatusType.Action, "Selected group " + groupindex);
			General.Interface.RedrawDisplay();
		}
		
		// Select actions
		[BeginAction("selectgroup1")] internal void SelectGroup1() { SelectGroup(0); }
		[BeginAction("selectgroup2")] internal void SelectGroup2() { SelectGroup(1); }
		[BeginAction("selectgroup3")] internal void SelectGroup3() { SelectGroup(2); }
		[BeginAction("selectgroup4")] internal void SelectGroup4() { SelectGroup(3); }
		[BeginAction("selectgroup5")] internal void SelectGroup5() { SelectGroup(4); }
		[BeginAction("selectgroup6")] internal void SelectGroup6() { SelectGroup(5); }
		[BeginAction("selectgroup7")] internal void SelectGroup7() { SelectGroup(6); }
		[BeginAction("selectgroup8")] internal void SelectGroup8() { SelectGroup(7); }
		[BeginAction("selectgroup9")] internal void SelectGroup9() { SelectGroup(8); }
		[BeginAction("selectgroup10")] internal void SelectGroup10() { SelectGroup(9); }
		
		// Assign actions
		[BeginAction("assigngroup1")] internal void AssignGroup1() { AddSelectionToGroup(0); }
		[BeginAction("assigngroup2")] internal void AssignGroup2() { AddSelectionToGroup(1); }
		[BeginAction("assigngroup3")] internal void AssignGroup3() { AddSelectionToGroup(2); }
		[BeginAction("assigngroup4")] internal void AssignGroup4() { AddSelectionToGroup(3); }
		[BeginAction("assigngroup5")] internal void AssignGroup5() { AddSelectionToGroup(4); }
		[BeginAction("assigngroup6")] internal void AssignGroup6() { AddSelectionToGroup(5); }
		[BeginAction("assigngroup7")] internal void AssignGroup7() { AddSelectionToGroup(6); }
		[BeginAction("assigngroup8")] internal void AssignGroup8() { AddSelectionToGroup(7); }
		[BeginAction("assigngroup9")] internal void AssignGroup9() { AddSelectionToGroup(8); }
		[BeginAction("assigngroup10")] internal void AssignGroup10() { AddSelectionToGroup(9); }
		
		#endregion
		
		#region ================== Script Editing
		
		// Show the script editor
		[BeginAction("openscripteditor")]
		internal void ShowScriptEditor()
		{
			Cursor.Current = Cursors.WaitCursor;
			
			if(scriptwindow == null)
			{
				// Load the window

                // DON'T USE
                /*if (General.Map.FormatInterface.InDoom64Mode)   // villsa
                {
                    MapInfoForm mapinfowindow = new MapInfoForm();
                    DialogResult result = mapinfowindow.ShowDialog(MainForm.ActiveForm);
                    mapinfowindow.Dispose();
                }
                else*/
                    scriptwindow = new ScriptEditorForm();
			}

            //if (!General.Map.FormatInterface.InDoom64Mode)  // villsa
            //{
                // Window not yet visible?
                if (!scriptwindow.Visible)
                {
                    // Show the window
                    if (General.Settings.ScriptOnTop)
                    {
                        if (scriptwindow.Visible && (scriptwindow.Owner == null)) scriptwindow.Hide();
                        scriptwindow.Show(General.MainWindow);
                    }
                    else
                    {
                        if (scriptwindow.Visible && (scriptwindow.Owner != null)) scriptwindow.Hide();
                        scriptwindow.Show();
                    }
                }
                scriptwindow.Activate();
                scriptwindow.Focus();
            //}
			Cursor.Current = Cursors.Default;
			
			// Scripts (like decompiled macros) may have been loaded as changed
			General.MainWindow.UpdateMapChangedStatus();
		}
		
		// Some maps have compiled macros (MACROS lump) but lack the source script (SCRIPTS lump).
		// When the given script lump is missing or empty, and the script configuration compiles
		// into a lump that contains macros, this decompiles those macros into script source.
		// Returns null when there is nothing to decompile or when decompiling failed.
		internal byte[] DecompileMissingScript(string scriptlumpname)
		{
			MapLumpInfo lumpinfo;
			if(!config.MapLumps.TryGetValue(scriptlumpname, out lumpinfo)) return null;
			
			// Only for script types that are compiled by BLAM into a result lump
			ScriptConfiguration scriptconfig = lumpinfo.script;
			if((scriptconfig == null) || (scriptconfig.Compiler == null)) return null;
			if(scriptconfig.Compiler.ProgramInterface != "BlamCompiler") return null;
			if(string.IsNullOrEmpty(scriptconfig.ResultLump)) return null;
			
			// Is the source script really missing?
			MemoryStream scriptdata = GetLumpData(scriptlumpname);
			if((scriptdata != null) && (scriptdata.Length > 0)) return null;
			
			// Are there any macros to decompile?
			MemoryStream macrodata = GetLumpData(scriptconfig.ResultLump);
			if((macrodata == null) || !BlamCompiler.HasMacroActions(macrodata.ToArray())) return null;
			
			BlamCompiler compiler = null;
			try
			{
				compiler = scriptconfig.Compiler.Create() as BlamCompiler;
				if(compiler == null) return null;
				return compiler.Decompile(macrodata.ToArray());
			}
			catch(Exception e)
			{
				General.ErrorLogger.Add(ErrorType.Warning, "Unable to decompile the " + scriptconfig.ResultLump + " lump into the " + scriptlumpname + " script. " + e.GetType().Name + ": " + e.Message);
				return null;
			}
			finally
			{
				if(compiler != null) compiler.Dispose();
			}
		}
		
		// This asks the user to save changes in script files
		// Returns false when cancelled by the user
		internal bool AskSaveScriptChanges()
		{
			// Window open?
			if(IsScriptsWindowOpen)
			{
				// Ask to save changes
				// This also saves implicitly
				return scriptwindow.AskSaveAll();
			}
			else
			{
				// No problems
				return true;
			}
		}

		// This applies the changed status for internal scripts
		internal void ApplyScriptChanged()
		{
			// The script editor window may already be closed, closing or disposed by
			// the time this is called (for example when Windows delivers another
			// WM_CLOSE while the editor is busy saving, or when the map was closed
			// while the editor was still open). In that case there is nothing left
			// to pick up implicit changes from, so don't dereference it.
			if(!IsScriptsWindowOpen) return;

			// Remember if lumps are changed
			scriptschanged |= scriptwindow.Editor.CheckImplicitChanges();
		}
		
		// Close the script editor
		// Specify true for the closing parameter when
		// the window is already in the closing process
		internal void CloseScriptEditor(bool closing)
		{
			if(scriptwindow != null)
			{
				if(!scriptwindow.IsDisposed)
				{
					// Remember what files were open
					scriptwindow.Editor.WriteOpenTabToConfiguration();
					
					// Close now
					if(!closing) scriptwindow.Close();
				}
				
				// Done
				scriptwindow = null;
				
				// The user closed the script editor: show the changes to the texture animations
				if(closing) ApplyGlobalLumpChanges();
			}
		}
		
		// This checks if the scripts are changed
		internal bool CheckScriptChanged()
		{
			if(IsScriptsWindowOpen)
			{
				// Check if scripts are changed			
				return scriptschanged || scriptwindow.Editor.CheckImplicitChanges();
			}
			else
			{
				// Check if scripts are changed			
				return scriptschanged;
			}
		}

		// This compiles all lumps that require compiling and stores the results
		// Returns true when our code worked properly (even when the compiler returned errors)
		private bool CompileScriptLumps()
		{
			bool success = true;
			errors.Clear();
			
			// Go for all the map lumps
			foreach(MapLumpInfo lumpinfo in config.MapLumps.Values)
			{
				// Is this a script lump?
				if(lumpinfo.script != null)
				{
					// Compile it now
					success &= CompileLump(lumpinfo.name, false);
				}
			}
			return success;
		}
		
		// This compiles a script lump and returns any errors that may have occurred
		// Returns true when our code worked properly (even when the compiler returned errors)
		internal bool CompileLump(string lumpname, bool clearerrors)
		{
			string inputfile, outputfile, sourcefile;
			Compiler compiler;
			byte[] filedata;
			string reallumpname = lumpname;
			
			// Find the lump
			if(lumpname == CONFIG_MAP_HEADER) reallumpname = TEMP_MAP_HEADER;
			Lump lump = tempwad.FindLump(reallumpname);
			if(lump == null) throw new Exception("No such lump in temporary wad file '" + reallumpname + "'.");
			
			// Determine source file
			if(filepathname.Length > 0)
				sourcefile = filepathname;
			else
				sourcefile = tempwad.Filename;
			
			// New list of errors
			if(clearerrors) errors.Clear();
			
			// Determine the script configuration to use
			ScriptConfiguration scriptconfig = config.MapLumps[lumpname].script;
			if(scriptconfig.Compiler != null)
			{
				try
				{
					// Initialize compiler
					compiler = scriptconfig.Compiler.Create();
				}
				catch(Exception e)
				{
					// Fail
					errors.Add(new CompilerError("Unable to initialize compiler. " + e.GetType().Name + ": " + e.Message));
					return false;
				}

				try
				{
					// Write lump data to temp script file in compiler's temp directory
					inputfile = General.MakeTempFilename(compiler.Location, "tmp");
					lump.Stream.Seek(0, SeekOrigin.Begin);
					BinaryReader reader = new BinaryReader(lump.Stream);
					File.WriteAllBytes(inputfile, reader.ReadBytes((int)lump.Stream.Length));
				}
				catch(Exception e)
				{
					// Fail
					compiler.Dispose();
					errors.Add(new CompilerError("Unable to write script to working file. " + e.GetType().Name + ": " + e.Message));
					return false;
				}
				
				// Make random output filename
				outputfile = General.MakeTempFilename(compiler.Location, "tmp");
				
				// Run compiler
				compiler.Parameters = scriptconfig.Parameters;
				compiler.InputFile = Path.GetFileName(inputfile);
				compiler.OutputFile = Path.GetFileName(outputfile);
				compiler.SourceFile = sourcefile;
				compiler.WorkingDirectory = Path.GetDirectoryName(inputfile);
				if(compiler.Run())
				{
					// Process errors
					foreach(CompilerError e in compiler.Errors)
					{
						CompilerError newerror = e;

						// If the error's filename equals our temporary file,
						// use the lump name instead and prefix it with ?
						if(string.Compare(e.filename, inputfile, true) == 0)
							newerror.filename = "?" + reallumpname;

						errors.Add(newerror);
					}

					// No errors?
					if(compiler.Errors.Length == 0)
					{
						// Output file exists?
						if(File.Exists(outputfile))
						{
							// Copy output file data into a lump?
							if(!string.IsNullOrEmpty(scriptconfig.ResultLump))
							{
								// Do that now then
								try
								{
									filedata = File.ReadAllBytes(outputfile);
								}
								catch(Exception e)
								{
									// Fail
									compiler.Dispose();
									errors.Add(new CompilerError("Unable to read compiler output file. " + e.GetType().Name + ": " + e.Message));
									return false;
								}

								// Store data
								MemoryStream stream = new MemoryStream(filedata);
								SetLumpData(scriptconfig.ResultLump, stream);
							}
						}
					}

					// Clean up
					compiler.Dispose();
					
					// Done
					return true;
				}
				else
				{
					// Fail
					compiler.Dispose();
					errors = null;
					return false;
				}
			}
			else
			{
				// No compiler to run for this script type
				return true;
			}
		}
		
		// This clears all compiler errors
		internal void ClearCompilerErrors()
		{
			errors.Clear();
		}
		
		#endregion
		
		#region ================== Methods

		// This updates everything after the configuration or settings have been changed
		internal void UpdateConfiguration()
		{
			// Update map
			map.UpdateConfiguration();

			// Update settings
			renderer3d.CreateProjection();

			// Things filters
			General.MainWindow.UpdateThingsFilters();
		}
		
		// This changes thing filter
		public void ChangeThingFilter(ThingsFilter newfilter)
		{
			// We have a special filter for null
			if(newfilter == null) newfilter = new NullThingsFilter();
			
			// Deactivate old filter
			if(thingsfilter != null) thingsfilter.Deactivate();

			// Change
			thingsfilter = newfilter;

			// Activate filter
			thingsfilter.Activate();

			// Update interface
			General.MainWindow.ReflectThingsFilter();

			// Redraw
			General.MainWindow.RedrawDisplay();
		}
		
		// This sets a new mapset for editing
		internal void ChangeMapSet(MapSet newmap)
		{
			// Let the plugin and editing mode know
			General.Plugins.OnMapSetChangeBegin();
			if(General.Editing.Mode != null) General.Editing.Mode.OnMapSetChangeBegin();
			this.visualcamera.Sector = null;

			// Can't have a selection in an old map set
			map.ClearAllSelected();

			// Reset surfaces
			renderer2d.Surfaces.Reset();
			
			// Apply
			map.Dispose();
			map = newmap;
			map.UpdateConfiguration();
			map.SnapAllToAccuracy();
			map.Update();
			thingsfilter.Update();
			
			// Let the plugin and editing mode know
			General.Plugins.OnMapSetChangeEnd();
			if(General.Editing.Mode != null) General.Editing.Mode.OnMapSetChangeEnd();
		}
		
		// This checks if any of the resource files were changed outside of the editor and asks
		// if the resources should be reloaded. The map itself is never reloaded or changed by this.
		// This is called when the editor window is activated again (after switching back from another
		// application), so the files are only checked when it is actually useful.
		internal void CheckResourcesChanged()
		{
			// Already busy with this?
			if(checkingresources || (data == null)) return;
			
			List<string> changed = data.GetChangedResources();
			if(changed.Count == 0) return;
			
			checkingresources = true;
			try
			{
				// Remember the current state, so we only ask again when the files change again
				data.UpdateResourceStamps();
				
				// Make the list of files to show
				string filelist = "";
				for(int i = 0; (i < changed.Count) && (i < 5); i++) filelist += "\n  " + changed[i];
				if(changed.Count > 5) filelist += "\n  (and " + (changed.Count - 5) + " more)";
				
				DialogResult result = General.ShowWarningMessage("The following resources were changed outside of Doom Builder 64 Classic:" + filelist +
					"\n\nDo you want to reload the resources? (Your map will not be reloaded or changed.)", MessageBoxButtons.YesNo);
				
				if(result == DialogResult.Yes) DoReloadResource();
			}
			finally
			{
				checkingresources = false;
			}
		}
		
		// This reloads resources
		[BeginAction("reloadresources")]
		internal void DoReloadResource()
		{
			// Set this to false so we can see if errors are added
			General.ErrorLogger.IsErrorAdded = false;

			ReloadResources();

			if(General.ErrorLogger.IsErrorAdded)
			{
				// Show any errors if preferred
				General.MainWindow.DisplayStatus(StatusType.Warning, "There were errors during resources loading!");
				if(General.Settings.ShowErrorsWindow) General.MainWindow.ShowErrors();
			}
			else
				General.MainWindow.DisplayReady();

		}
		internal void ReloadResources()
		{
			DataLocation maplocation;
			StatusInfo oldstatus;
			Cursor oldcursor;
			
			// Keep old display info
			oldstatus = General.MainWindow.Status;
			oldcursor = Cursor.Current;
			
			// The script editor starts with the SCRIPTS again
			if(options.ScriptEditorTab.StartsWith("global:", StringComparison.Ordinal)) options.ScriptEditorTab = "";
			
			// Show status
			General.MainWindow.DisplayStatus(StatusType.Busy, "Reloading data resources...");
			Cursor.Current = Cursors.WaitCursor;
			
			// Clean up
			data.Dispose();
			data = null;
			config = null;
			configinfo = null;
			GC.Collect();
			GC.WaitForPendingFinalizers();
			
			// Reload game configuration
			General.WriteLogLine("Reloading game configuration...");
			configinfo = General.GetConfigurationInfo(options.ConfigFile);
			config = new GameConfiguration(General.LoadGameConfiguration(options.ConfigFile));
			General.Editing.UpdateCurrentEditModes();
			
			// Reload data resources
            InvalidateSkyFlats();
			General.WriteLogLine("Reloading data resources...");
			resolvetexturehashes = false;
			data = new DataManager();
			if(!string.IsNullOrEmpty(filepathname))
			{
				maplocation = new DataLocation(DataLocation.RESOURCE_WAD, filepathname, false, false, false);
				data.Load(configinfo.Resources, options.Resources, maplocation);
			}
			else
			{
				data.Load(configinfo.Resources, options.Resources);
			}
			
			// Apply new settings to map elements
			map.UpdateConfiguration();

			// Re-link the background image
			grid.LinkBackground();
			
			// Inform all plugins that the resources are reloaded
			General.Plugins.ReloadResources();
			
			// Inform editing mode that the resources are reloaded
			if(General.Editing.Mode != null) General.Editing.Mode.OnReloadResources();
			
			// Reset status
			General.MainWindow.DisplayStatus(oldstatus);
			Cursor.Current = oldcursor;
		}

		// Game Configuration action
		[BeginAction("mapoptions")]
		internal void ShowMapOptions()
		{
			// Cancel volatile mode, if any
			General.Editing.DisengageVolatileMode();
			
			// Show map options dialog
			MapOptionsForm optionsform = new MapOptionsForm(options);
			if(optionsform.ShowDialog(General.MainWindow) == DialogResult.OK)
			{
				// Update interface
				General.MainWindow.UpdateInterface();

				// Stop data manager
				data.Dispose();
				
				// Apply new options
				this.options = optionsform.Options;

				// Load new game configuration
				General.WriteLogLine("Loading game configuration...");
				configinfo = General.GetConfigurationInfo(options.ConfigFile);
				config = new GameConfiguration(General.LoadGameConfiguration(options.ConfigFile));
				configinfo.ApplyDefaults(config);
				General.Editing.UpdateCurrentEditModes();
				
				// Setup new map format IO
				General.WriteLogLine("Initializing map format interface " + config.FormatInterface + "...");
				io = MapSetIO.Create(config.FormatInterface, tempwad, this);

				// Create required lumps if they don't exist yet
				CreateRequiredLumps(tempwad, TEMP_MAP_HEADER);

				// Let the plugins know
				General.Plugins.MapReconfigure();
				
				// Update interface
				General.MainWindow.SetupInterface();
				General.MainWindow.UpdateThingsFilters();
				General.MainWindow.UpdateInterface();
				
				// Reload resources
				ReloadResources();
				
				// Done
				General.MainWindow.DisplayReady();
			}

			// Done
			optionsform.Dispose();
		}

		// This shows the things filters setup
		[BeginAction("thingsfilterssetup")]
		internal void ShowThingsFiltersSetup()
		{
			// Show things filter dialog
			ThingsFiltersForm f = new ThingsFiltersForm();
			f.ShowDialog(General.MainWindow);
			f.Dispose();
			General.MainWindow.UpdateThingsFilters();
		}
		
		// This returns true is the given type matches
		public bool IsType(Type t)
		{
			return io.GetType().Equals(t);
		}

		#endregion
	}
}
