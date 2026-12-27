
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
using CodeImp.DoomBuilder.Windows;
using CodeImp.DoomBuilder.IO;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.Rendering;
using CodeImp.DoomBuilder.Geometry;
using CodeImp.DoomBuilder.Editing;
using CodeImp.DoomBuilder.Actions;
using CodeImp.DoomBuilder.VisualModes;
using CodeImp.DoomBuilder.Config;

#endregion

namespace CodeImp.DoomBuilder.BuilderModes
{
	[EditMode(DisplayName = "Visual Mode",
			  SwitchAction = "visualmode",		// Action name used to switch to this mode
			  ButtonImage = "VisualMode.png",	// Image resource name for the button
			  ButtonOrder = 0,					// Position of the button (lower is more to the left)
			  ButtonGroup = "001_visual",
			  UseByDefault = true)]

	public class BaseVisualMode : VisualMode
	{
		#region ================== Constants
		
		// Object picking
		private const double PICK_INTERVAL = 80.0d;
		private const float PICK_RANGE = 0.98f;

		// Gravity
		private const float GRAVITY = -0.06f;
		private const float CAMERA_FLOOR_OFFSET = 56f;		// same as in doom64
		private const float CAMERA_CEILING_OFFSET = 10f;
		
		#endregion
		
		#region ================== Variables

		// Gravity
		private Vector3D gravity;
		private float cameraflooroffset = 56f;		// same as in doom64
		private float cameraceilingoffset = 10f;
		
		// Object picking
		private VisualPickResult target;
		private double lastpicktime;
		private bool locktarget;
		
		// This is true when a selection was made because the action is performed
		// on an object that was not selected. In this case the previous selection
		// is cleared and the targeted object is temporarely selected to perform
		// the action on. After the action is completed, the object is deselected.
		private bool singleselection;
		
		// We keep these to determine if we need to make a new undo level
		private bool selectionchanged;
		private int lastundogroup;
		private VisualActionResult actionresult;
		private bool undocreated;

		// List of selected objects when an action is performed
		private List<IVisualEventReceiver> selectedobjects;

		// The thing that is being dragged with the edit button, if any
		private BaseVisualThing draggingthing;

		// Set by cutting things, so the delete that follows only deletes the things
		private bool thingsonlydelete;
		private bool thingsdeleted;
		private int editpresscount;
		
		#endregion
		
		#region ================== Properties

		public override object HighlightedObject
		{
			get
			{
				// Enhanced edit actions use the donor proxy, never the physical receptor.
                if(target.picked is EnhancedPreviewGeometry) return null;
				// Geometry picked?
				if(target.picked is VisualGeometry)
				{
					VisualGeometry pickedgeo = (target.picked as VisualGeometry);

					if(pickedgeo.Sidedef != null)
						return pickedgeo.Sidedef;
					else if(pickedgeo.Sector != null)
						return pickedgeo.Sector;
					else
						return null;
				}
				// Thing picked?
				else if(target.picked is VisualThing)
				{
					VisualThing pickedthing = (target.picked as VisualThing);
					return pickedthing.Thing;
				}
				else
				{
					return null;
				}
			}
		}

		public new IRenderer3D Renderer { get { return renderer; } }
		
		public bool IsSingleSelection { get { return singleselection; } }
		public bool SelectionChanged { get { return selectionchanged; } set { selectionchanged |= value; } }

		#endregion
		
		#region ================== Constructor / Disposer

		// Constructor
		public BaseVisualMode()
		{
			// Initialize
			this.gravity = new Vector3D(0.0f, 0.0f, 0.0f);
			this.selectedobjects = new List<IVisualEventReceiver>();
			
			// We have no destructor
			GC.SuppressFinalize(this);
		}

		// Disposer
		public override void Dispose()
		{
			// Not already disposed?
			if(!isdisposed)
			{
				// Clean up
				
				// Done
				base.Dispose();
			}
		}

		#endregion
		
		#region ================== Methods
		
		// This calculates brightness level
		internal int CalculateBrightness(int level)
		{
			return renderer.CalculateBrightness(level);
		}
		
		// This counts how many times the edit button was pressed
		internal int EditPressCount { get { return editpresscount; } }

		// This is called by a thing when it was deleted
		internal void ThingsWereDeleted()
		{
			thingsdeleted = true;
		}

		// This rotates a vector
		private static Vector2D RotateVector(Vector2D v, float angle)
		{
			float sin = (float)Math.Sin(angle);
			float cos = (float)Math.Cos(angle);
			return new Vector2D((v.x * cos) - (v.y * sin), (v.x * sin) + (v.y * cos));
		}

		// This finds the sector at the given position
		private Sector FindSectorAt(Vector2D p)
		{
			foreach(Sector s in blockmap.GetBlock(blockmap.GetBlockCoordinates(p)).Sectors)
			{
				if(s.Intersect(p)) return s;
			}

			return null;
		}

		// This recreates all the visual things after things were added or removed
		private void RefreshThings()
		{
			foreach(KeyValuePair<Thing, VisualThing> vt in allthings)
				vt.Value.Dispose();

			allthings = new Dictionary<Thing, VisualThing>(allthings.Count);
			visiblesectors.Clear();
			visibleblocks.Clear();
			visiblegeometry.Clear();
			visiblethings.Clear();

			FillBlockMap();
			DoCulling();
			RebuildSelectedObjectsList();
			PickTarget();
		}

		// This places a pasted thing. The height is only changed when haveworldz is set. Returns
		// false when the position is not inside a sector (the thing is still moved there).
		private bool PlacePastedThing(Thing t, Vector2D xy, bool haveworldz, float worldz, float angle)
		{
			Vector2D newxy = new Vector2D((float)Math.Round(xy.x), (float)Math.Round(xy.y));
			Sector s = FindSectorAt(newxy);
			float zoffset = t.Position.z;

			if((s != null) && General.Map.FormatInterface.HasThingHeight)
			{
				ThingTypeInfo info = General.Map.Data.GetThingInfo(t.Type);
				if(info.AbsoluteZ)
				{
					if(haveworldz) zoffset = worldz;
				}
				else
				{
					// Keep the thing between the floor and the ceiling
					float maxoffset = Math.Max(0.0f, (float)(s.CeilHeight - s.FloorHeight) - info.Height);
					if(haveworldz)
					{
						if(info.Hangs)
							zoffset = (s.CeilHeight - info.Height) - worldz;
						else
							zoffset = worldz - s.FloorHeight;
					}

					zoffset = Math.Max(0.0f, Math.Min(zoffset, maxoffset));
				}

				zoffset = (float)Math.Round(zoffset);
			}

			t.Move(new Vector3D(newxy.x, newxy.y, zoffset));
			t.Rotate(Angle2D.DoomToReal(Angle2D.RealToDoom(Angle2D.Normalized(angle))));
			return (s != null);
		}

		// This is called by a thing when it starts being dragged
		internal void SetDraggingThing(BaseVisualThing t)
		{
			draggingthing = t;
		}

		// This adds a selected object
		internal void AddSelectedObject(IVisualEventReceiver obj)
		{
			selectedobjects.Add(obj);
			selectionchanged = true;
            if(enhancedpreview != null) lastundogroup = UndoGroup.None;
		}
		
		// This removes a selected object
		internal void RemoveSelectedObject(IVisualEventReceiver obj)
		{
			selectedobjects.Remove(obj);
			selectionchanged = true;
            if(enhancedpreview != null) lastundogroup = UndoGroup.None;
		}
		
		// This is called before an action is performed
		public void PreAction(int multiselectionundogroup)
		{
            enhancedclaims.Clear();
			actionresult = new VisualActionResult();
			
			PickTargetUnlocked();
			
			// If the action is not performed on a selected object, clear the
			// current selection and make a temporary selection for the target.
			if((target.picked != null) && !TargetSelected && (BuilderPlug.Me.VisualModeClearSelection || (selectedobjects.Count == 0)))
			{
				// Single object, no selection
				singleselection = true;
				ClearSelection();
				undocreated = false;
			}
			else
			{
				singleselection = false;
				
				// Check if we should make a new undo level
				// We don't want to do this if this is the same action with the same
				// selection and the action wants to group the undo levels
				if((lastundogroup != multiselectionundogroup) || (lastundogroup == UndoGroup.None) ||
				   (multiselectionundogroup == UndoGroup.None) || selectionchanged)
				{
					// We want to create a new undo level, but not just yet
					lastundogroup = multiselectionundogroup;
					undocreated = false;
				}
				else
				{
					// We don't want to make a new undo level (changes will be combined)
					undocreated = true;
				}
			}
		}

		// Called before an action is performed. This does not make an undo level
		private void PreActionNoChange()
		{
            enhancedclaims.Clear();
			actionresult = new VisualActionResult();
			singleselection = false;
			undocreated = false;
		}
		
		// This is called after an action is performed
		private void PostAction()
		{
			if(!string.IsNullOrEmpty(actionresult.displaystatus))
				General.Interface.DisplayStatus(StatusType.Action, actionresult.displaystatus);

			// Reset changed flags
			foreach(KeyValuePair<Sector, VisualSector> vs in allsectors)
			{
				BaseVisualSector bvs = (vs.Value as BaseVisualSector);
				bvs.Floor.Changed = false;
				bvs.Ceiling.Changed = false;
			}
			
			selectionchanged = false;
            // An enhanced action may legitimately be a no-op (e.g. an
            // offset on a flat). Do not group the next edit with a missing undo.
            if(enhancedpreview != null && !undocreated) lastundogroup = UndoGroup.None;
			
			if(singleselection)
				ClearSelection();
			
			UpdateChangedObjects();
			ShowTargetInfo();
		}
		
		// This sets the result for an action
		public void SetActionResult(VisualActionResult result)
		{
			actionresult = result;
		}

		// This sets the result for an action
		public void SetActionResult(string displaystatus)
		{
			actionresult = new VisualActionResult();
			actionresult.displaystatus = displaystatus;
		}
		
		// This creates an undo, when only a single selection is made
		// When a multi-selection is made, the undo is created by the PreAction function
		public int CreateUndo(string description, int group, int grouptag)
		{
			if(!undocreated)
			{
				undocreated = true;

				if(singleselection)
					return General.Map.UndoRedo.CreateUndo(description, this, group, grouptag);
				else
					return General.Map.UndoRedo.CreateUndo(description, this, UndoGroup.None, 0);
			}
			else
			{
				return 0;
			}
		}

		// This creates an undo, when only a single selection is made
		// When a multi-selection is made, the undo is created by the PreAction function
		public int CreateUndo(string description)
		{
			return CreateUndo(description, UndoGroup.None, 0);
		}

		// This makes a list of the selected object
		private void RebuildSelectedObjectsList()
		{
			// Make list of selected objects
			selectedobjects = new List<IVisualEventReceiver>();
			foreach(KeyValuePair<Sector, VisualSector> vs in allsectors)
			{
				BaseVisualSector bvs = (BaseVisualSector)vs.Value;
				if((bvs.Floor != null) && bvs.Floor.Selected) selectedobjects.Add(bvs.Floor);
				if((bvs.Ceiling != null) && bvs.Ceiling.Selected) selectedobjects.Add(bvs.Ceiling);
				foreach(Sidedef sd in vs.Key.Sidedefs)
				{
					List<VisualGeometry> sidedefgeos = bvs.GetSidedefGeometry(sd);
					foreach(VisualGeometry sdg in sidedefgeos)
					{
						if(sdg.Selected && sdg is IVisualEventReceiver) selectedobjects.Add((IVisualEventReceiver)sdg);
					}
				}
			}

			foreach(KeyValuePair<Thing, VisualThing> vt in allthings)
			{
				BaseVisualThing bvt = (BaseVisualThing)vt.Value;
				if(bvt.Selected) selectedobjects.Add(bvt);
			}
		}

        // Only CPU vertex generation is deferred. Sector creation, texture lookup,
        // wall setup and publishing geometry remain on the editor thread.
        private List<PlaneBuildJob> planejobs;
        private EnhancedVisualPreview enhancedpreview;
        private bool enhanceddirty, enhancedtexturesdirty;
        // Dedupe edits by actual authoring property, not by rendered face.
        private readonly Dictionary<MapElement, int> enhancedclaims = new Dictionary<MapElement, int>();

        internal int ClaimEnhancedEdit(MapElement source, int mask)
        {
            if(enhancedpreview == null || !enhancedpreview.HasLinks) return mask;
            int previous;
            enhancedclaims.TryGetValue(source, out previous);
            enhancedclaims[source] = previous | mask;
            return mask & ~previous;
        }

        internal void EnhancedSourceChanged(Sector source, bool textures)
        {
            enhanceddirty = true;
            enhancedtexturesdirty |= textures;
            General.Map.IsChanged = true;
            source.UpdateCache();
            // The detached donor may not have a visual sector yet.
            if(VisualSectorExists(source))
                ((BaseVisualSector)GetVisualSector(source)).UpdateSectorGeometry(true);
            else
                foreach(Sidedef side in source.Sidedefs)
                    if(side.Other != null && VisualSectorExists(side.Other.Sector))
                        ((BaseVisualSector)GetVisualSector(side.Other.Sector)).Changed = true;
        }

        private EnhancedEditTarget EnhancedTarget
        {
            get
            {
                EnhancedPreviewGeometry preview = target.picked as EnhancedPreviewGeometry;
                return preview != null ? preview.EditTarget : null;
            }
        }

        private bool TargetSelected
        {
            get
            {
                EnhancedEditTarget t = EnhancedTarget;
                return t != null ? t.Selected : target.picked != null && target.picked.Selected;
            }
        }
        internal EnhancedVisualPreview EnhancedPreview { get { return enhancedpreview; } }
        internal EnhancedPreviewGeometry PickedEnhancedGeometry { get { return target.picked as EnhancedPreviewGeometry; } }

        private void RefreshEnhancedPreview()
        {
            enhancedpreview = EnhancedSurfaceEditor.Active ? new EnhancedVisualPreview() : null;
            enhancedclaims.Clear();
            enhanceddirty = enhancedtexturesdirty = false;
        }

        private sealed class PlaneBuildJob
        {
            public Func<WorldVertex[]> Build;
            public Action<WorldVertex[]> Publish;
            public WorldVertex[] Result;
        }

        internal void BuildGeometry(Func<WorldVertex[]> build, Action<WorldVertex[]> publish)
        {
            if(planejobs == null) publish(build());
            else planejobs.Add(new PlaneBuildJob { Build = build, Publish = publish });
        }

        protected override void PrepareVisualSectors(IEnumerable<Sidedef> sidedefs)
        {
            if(Environment.ProcessorCount < 3) return;
            List<Sector> pending = new List<Sector>();
            HashSet<Sector> seen = new HashSet<Sector>();
            foreach(Sidedef sd in sidedefs)
                if(!allsectors.ContainsKey(sd.Sector) && seen.Add(sd.Sector)) pending.Add(sd.Sector);
            if(pending.Count < 8) return;

            List<PlaneBuildJob> jobs = new List<PlaneBuildJob>();
            List<VisualSector> created = new List<VisualSector>();
            planejobs = jobs;
            try
            {
                foreach(Sector s in pending) created.Add(CreateVisualSector(s));
                planejobs = null;
                int next = -1;
                Exception failure = null;
                object failurelock = new object();
                System.Threading.ThreadStart work = delegate
                {
                    try
                    {
                        int index;
                        while((index = System.Threading.Interlocked.Increment(ref next)) < jobs.Count)
                            jobs[index].Result = jobs[index].Build();
                    }
                    catch(Exception ex) { lock(failurelock) { if(failure == null) failure = ex; } }
                };
                int count = Math.Min(Math.Min(Environment.ProcessorCount - 1, 8), jobs.Count);
                List<System.Threading.Thread> workers = new List<System.Threading.Thread>();
                try
                {
                    for(int i = 1; i < count; i++)
                    {
                        System.Threading.Thread worker = new System.Threading.Thread(work);
                        worker.IsBackground = true;
                        worker.Start();
                        workers.Add(worker);
                    }
                    work();
                }
                finally { foreach(System.Threading.Thread worker in workers) worker.Join(); }
                if(failure != null) throw new InvalidOperationException("Visual geometry preparation failed.", failure);
                foreach(PlaneBuildJob job in jobs) job.Publish(job.Result);
                for(int i = 0; i < pending.Count; i++)
                    if(created[i] != null) allsectors.Add(pending[i], created[i]);
            }
            catch
            {
                // Fall back to the ordinary synchronous culling path.
                foreach(VisualSector sector in created)
                    if(sector != null) { allsectors.Remove(sector.Sector); sector.Dispose(); }
            }
            finally { planejobs = null; }
        }

		// This creates a visual sector
		protected override VisualSector CreateVisualSector(Sector s)
		{
			BaseVisualSector vs = new BaseVisualSector(this, s);
			return vs;
		}
		
		// This creates a visual thing
		protected override VisualThing CreateVisualThing(Thing t)
		{
			BaseVisualThing vt = new BaseVisualThing(this, t);
			return vt.Setup() ? vt : null;
		}

		// This locks the target so that it isn't changed until unlocked
		public void LockTarget()
		{
			locktarget = true;
		}
		
		// This unlocks the target so that is changes to the aimed geometry again
		public void UnlockTarget()
		{
			locktarget = false;
		}
		
		// This picks a new target, if not locked
		private void PickTargetUnlocked()
		{
			if(!locktarget) PickTarget();
		}
		
		// This picks a new target
		private void PickTarget()
		{
			// Find the object we are aiming at
			Vector3D start = General.Map.VisualCamera.Position;
			Vector3D delta = General.Map.VisualCamera.Target - General.Map.VisualCamera.Position;
			delta = delta.GetFixedLength(General.Settings.ViewDistance * PICK_RANGE);
			VisualPickResult newtarget = PickObject(start, start + delta);
			
			// Should we update the info on panels?
			bool updateinfo = (newtarget.picked != target.picked);
			
			// Apply new target
			target = newtarget;

			// Show target info
			if(updateinfo) ShowTargetInfo();
		}

		// This shows the picked target information
		public void ShowTargetInfo()
		{
			// Show the real material source, not the physical receptor behind it.
            EnhancedPreviewGeometry preview = target.picked as EnhancedPreviewGeometry;
            if(preview != null)
            {
                if(preview.DonorSide != null) General.Interface.ShowLinedefInfo(preview.DonorSide.Line);
                else General.Interface.ShowSectorInfo(preview.ScrollSector);
                return;
            }
			// Any result?
			if(target.picked != null)
			{
				// Geometry picked?
				if(target.picked is VisualGeometry)
				{
					VisualGeometry pickedgeo = (target.picked as VisualGeometry);

					if(pickedgeo.Sidedef != null)
						General.Interface.ShowLinedefInfo(pickedgeo.Sidedef.Line);
					else if(pickedgeo.Sidedef == null)
						General.Interface.ShowSectorInfo(pickedgeo.Sector.Sector);
					else
						General.Interface.HideInfo();
				}
				// Thing picked?
				if(target.picked is VisualThing)
				{
					VisualThing pickedthing = (target.picked as VisualThing);
					General.Interface.ShowThingInfo(pickedthing.Thing);
				}
			}
			else
			{
				General.Interface.HideInfo();
			}
		}
		
		// This updates the VisualSectors and VisualThings that have their Changed property set
		private void UpdateChangedObjects()
		{
            // Donor edits can affect unrelated rooms. Refresh their cached
            // previews after edit actions, not on camera movement or every frame.
            bool refresh = enhancedpreview != null && enhancedpreview.HasLinks && (undocreated || enhanceddirty);
            // Ordinary donor property dialogs create their own undo levels.
            // Their Changed flags also need to invalidate remote receivers.
            if(!refresh && enhancedpreview != null && enhancedpreview.HasLinks)
                foreach(VisualSector vs in allsectors.Values)
                    if(((BaseVisualSector)vs).Changed) { refresh = true; break; }
            if(enhancedtexturesdirty) General.Map.Data.UpdateUsedTextures();
            enhanceddirty = enhancedtexturesdirty = false;
            // The cached links contain live MapElement references. Their
            // heights, textures and offsets are already current after edits.
            bool rebuilt = false;
			foreach(KeyValuePair<Sector, VisualSector> vs in allsectors)
			{
				BaseVisualSector bvs = (BaseVisualSector)vs.Value;
				if(bvs.Changed || (refresh && enhancedpreview.Affects(vs.Key)))
                {
                    bvs.Rebuild();
                    rebuilt = true;
                }
			}

			foreach(KeyValuePair<Thing, VisualThing> vt in allthings)
			{
				BaseVisualThing bvt = (BaseVisualThing)vt.Value;
				if(bvt.Changed) bvt.Rebuild();
			}
            // Rebuild the visibility list as it contains the old preview objects.
            if(rebuilt && enhancedpreview != null && enhancedpreview.HasLinks)
            {
                DoCulling();
                PickTargetUnlocked();
            }
		}
		
		#endregion
		
		#region ================== Events
		
		// Help!
		public override void OnHelp()
		{
			General.ShowHelp("e_visual.html");
		}

        private ToolStripButton skybutton, cleanbutton;
        private static ToolStripButton MakeViewButton(string title, string data, EventHandler click)
        {
            ToolStripButton button = new ToolStripButton();
            button.Text = title;
            button.ToolTipText = title;
            button.DisplayStyle = ToolStripItemDisplayStyle.Image;
            using(MemoryStream stream = new MemoryStream(Convert.FromBase64String(data)))
            using(System.Drawing.Image image = System.Drawing.Image.FromStream(stream))
                button.Image = new System.Drawing.Bitmap(image);
            button.Click += click;
            return button;
        }

        [BeginAction("toggleskyandfog")]
        public void ToggleSkyAndFog()
        {
            renderer.ShowSkyAndFog = !renderer.ShowSkyAndFog;
            if(skybutton != null) skybutton.Checked = renderer.ShowSkyAndFog;
            General.Interface.RedrawDisplay();
        }

        [BeginAction("togglecleanview")]
        public void ToggleCleanView()
        {
            renderer.CleanView = !renderer.CleanView;
            if(cleanbutton != null) cleanbutton.Checked = renderer.CleanView;
            General.Interface.RedrawDisplay();
        }

		// When entering this mode
		public override void OnEngage()
		{
            RefreshEnhancedPreview();
			base.OnEngage();
            skybutton = MakeViewButton("Show Sky and Fog", "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAACXBIWXMAAAsTAAALEwEAmpwYAAABtElEQVQ4jZWRTStEYRTH/+feZ2bcGTNlxkuEhFn5ACwoG6XEVrHwDWwVdlhY2PoGPoGysFAsZBYoRRaU8lJeBo0Yrx2dc+/cuWYITz33Puc5//M7Lw+YGb/tmVSEF9Jxlr/Yk5Br10fyma2uYACYvnmmKSKeYyZ4a74pxsl0HCHHxlv+A+9P73qfO89j4vSRSGiNnSmYqFGniC737iEQgYnPSUVQuvLZF5xlssUKosmwOp5uX7WSv1aA73pua6nlf81giogTjVHNsvjm+GUOn1xpK8HSa5Jxvr598O9IALKkjZWmJMQiBiRMVJu7FzoL0Sw1JHzQ6EVO4VQADPY2ayo1Pb5rM5bXT6mjvYpduiciwv7RnQsYG2qVhrwoVRQpegYOjnNlL6Hy8ZF0IPgbhZ8V2Dm8L3ObRMz+IaqUyKgIW2VkU+nYboJA5YUh+nPwQvq6arCxnf3CNjGnpILAkIqFyPxIwf3dtVjLXPuvZJyIAAoB8ncp+joq8s6BBAM9dVjdutIyTSRMSi/vWUIFrYiSdyHYllgEyxgLIdtCyJC35exuY4sNGO/e2BZUbwhDvfUK+QRnQwdc90wJ7wAAAABJRU5ErkJggg==", delegate { ToggleSkyAndFog(); });
            cleanbutton = MakeViewButton("Clean View", "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAACXBIWXMAABYWAAAWFgE/1zTDAAAAx0lEQVQ4jaVTMQ7DIAw0iI+gbhn6gnZC5RNZO+Y5HbPyCSq2vqBDtoqnUDlRIiAY0fQWizN3YBtYCAFyWGv3JABorVnO8VYxlWN4A+89KapBSskEip1zR/SglAqikkzW6yH3aZrj2HVzFJS47/uEM8ZsJjEEJT7dBgDA1iyNRw5NxtoUVCIGkOfrlkMOc3lpvFTCIr6Af78ipjwoThmkYgT7zaAVPF5gl7FRn+djtxG50iREvnE1OTzG2CTnSiBfYuvz/vszfQFtg2FU1bwFtAAAAABJRU5ErkJggg==", delegate { ToggleCleanView(); });
            skybutton.Checked = renderer.ShowSkyAndFog;
            cleanbutton.Checked = renderer.CleanView;
            General.Interface.AddButton(skybutton);
            General.Interface.AddButton(cleanbutton);

			// The sky definitions may have been edited since the last time
			General.Map.InvalidateSkyFlats();
			
			// Read settings
			cameraflooroffset = General.Map.Config.ReadSetting("cameraflooroffset", cameraflooroffset);
			cameraceilingoffset = General.Map.Config.ReadSetting("cameraceilingoffset", cameraceilingoffset);
		}

		// When returning to another mode
		public override void OnDisengage()
		{
			General.Interface.RemoveButton(skybutton);
            General.Interface.RemoveButton(cleanbutton);
            skybutton.Image.Dispose();
            cleanbutton.Image.Dispose();
            skybutton.Dispose();
            cleanbutton.Dispose();
            skybutton = cleanbutton = null;
            base.OnDisengage();
            enhancedpreview = null;
			General.Map.Map.Update();
		}
		
		// Processing
		public override void OnProcess(double deltatime)
		{
			// Process things?
			base.ProcessThings = (renderer.CleanView || BuilderPlug.Me.ShowVisualThings != 0);

			// A cut is done by now, so a delete is a normal delete again
			thingsonlydelete = false;
			
			// Setup the move multiplier depending on gravity
			Vector3D movemultiplier = new Vector3D(1.0f, 1.0f, 1.0f);
			if(BuilderPlug.Me.UseGravity) movemultiplier.z = 0.0f;
			General.Map.VisualCamera.MoveMultiplier = movemultiplier;
			
			// Apply gravity?
			if(BuilderPlug.Me.UseGravity && (General.Map.VisualCamera.Sector != null))
			{
				// Camera below floor level?
                if (General.Map.VisualCamera.Position.z <= (General.Map.VisualCamera.Sector.FloorHeight + CAMERA_FLOOR_OFFSET + 0.1f))
				{
					// Stay above floor
					gravity = new Vector3D(0.0f, 0.0f, 0.0f);
					General.Map.VisualCamera.Position = new Vector3D(General.Map.VisualCamera.Position.x,
																	 General.Map.VisualCamera.Position.y,
																	 General.Map.VisualCamera.Sector.FloorHeight + cameraflooroffset);
				}
				else
				{
					// Fall down
					gravity += new Vector3D(0.0f, 0.0f, (float)(GRAVITY * deltatime));
					General.Map.VisualCamera.Position += gravity;
				}
				
				// Camera above ceiling level?
				if(General.Map.VisualCamera.Position.z >= (General.Map.VisualCamera.Sector.CeilHeight - cameraceilingoffset - 0.1f))
				{
					// Stay below ceiling
					General.Map.VisualCamera.Position = new Vector3D(General.Map.VisualCamera.Position.x,
																	 General.Map.VisualCamera.Position.y,
																	 General.Map.VisualCamera.Sector.CeilHeight - cameraceilingoffset);
				}
			}
			else
			{
				gravity = new Vector3D(0.0f, 0.0f, 0.0f);
			}
			
			// Do processing
			base.OnProcess(deltatime);

			// Process visible geometry
			foreach(VisualGeometry g in visiblegeometry)
			{
                IVisualEventReceiver receiver = g as IVisualEventReceiver;
                if(receiver != null) receiver.OnProcess(deltatime);
                else
                {
                    EnhancedPreviewGeometry preview = g as EnhancedPreviewGeometry;
                    if(preview != null) preview.ProcessTexture();
                }
			}
			
			// Time to pick a new target?
			if(General.stopwatch.Elapsed.TotalMilliseconds > (lastpicktime + PICK_INTERVAL))
			{
				PickTargetUnlocked();
				lastpicktime = General.stopwatch.Elapsed.TotalMilliseconds;
			}
			
			// The mouse is always in motion
			MouseEventArgs args = new MouseEventArgs(General.Interface.MouseButtons, 0, 0, 0, 0);
			OnMouseMove(args);
		}
		
		// This draws a frame
		public override void OnRedrawDisplay()
		{
			// Start drawing
			if(renderer.Start())
			{
				// Use fog!
				renderer.SetFogMode(true);

				// Set target for highlighting
				if(BuilderPlug.Me.UseHighlight)
					renderer.SetHighlightedObject(target.picked);
				
				// Begin with geometry
				renderer.StartGeometry();

				// Render all visible sectors
				foreach(VisualGeometry g in visiblegeometry)
                {
                    EnhancedPreviewGeometry preview = g as EnhancedPreviewGeometry;
                    if(preview != null) preview.UpdateSelection();
                    renderer.AddSectorGeometry(g);
                }

				if(renderer.CleanView || BuilderPlug.Me.ShowVisualThings != 0)
				{
					// Render things in cages?
					renderer.DrawThingCages = ((BuilderPlug.Me.ShowVisualThings & 2) != 0);
					
					// Render all visible things
					foreach(VisualThing t in visiblethings)
						renderer.AddThingGeometry(t);
				}
				
				// Done rendering geometry
				renderer.FinishGeometry();
				
				// Render crosshair
				if(!renderer.CleanView) renderer.RenderCrosshair();
				
				// Present!
				renderer.Finish();
			}
		}
		
		// After resources were reloaded
		protected override void ResourcesReloaded()
		{
            RefreshEnhancedPreview();
			base.ResourcesReloaded();
			General.Map.InvalidateSkyFlats();
            if(enhancedpreview != null) RebuildSelectedObjectsList();
			PickTarget();
		}
		
		// This usually happens when geometry is changed by undo, redo, cut or paste actions
		// and uses the marks to check what needs to be reloaded.
		protected override void ResourcesReloadedPartial()
		{
            // Undo may replace donor objects or entire relationships. The
            // ordinary marked-sector refresh cannot see all their receptors.
            bool hadlinks = enhancedpreview != null && enhancedpreview.HasLinks;
            RefreshEnhancedPreview();
            if(hadlinks || (enhancedpreview != null && enhancedpreview.HasLinks))
            {
                ResourcesReloaded();
                return;
            }

			bool sectorsmarked = false;
			
			if(General.Map.UndoRedo.GeometryChanged)
			{
				// Let the core do this (it will just dispose the sectors that were changed)
				base.ResourcesReloadedPartial();
			}
			else
			{
				// Neighbour sectors must be updated as well
				foreach(Sector s in General.Map.Map.Sectors)
				{
					if(s.Marked)
					{
						sectorsmarked = true;
						foreach(Sidedef sd in s.Sidedefs)
						{
							sd.Marked = true;
							if(sd.Other != null) sd.Other.Marked = true;
						}
					}
				}
				
				// Go for all sidedefs to update
				foreach(Sidedef sd in General.Map.Map.Sidedefs)
				{
					if(sd.Marked && VisualSectorExists(sd.Sector))
					{
						BaseVisualSector vs = (BaseVisualSector)GetVisualSector(sd.Sector);
						VisualSidedefParts parts = vs.GetSidedefParts(sd);
						parts.SetupAllParts();
					}
				}
				
				// Go for all sectors to update
				foreach(Sector s in General.Map.Map.Sectors)
				{
					if(s.Marked && VisualSectorExists(s))
					{
						BaseVisualSector vs = (BaseVisualSector)GetVisualSector(s);
						vs.Floor.Setup();
						vs.Ceiling.Setup();
					}
				}
				
				if(!sectorsmarked)
				{
					// No sectors or geometry changed. So we only have
					// to update things when they have changed.
					foreach(KeyValuePair<Thing, VisualThing> vt in allthings)
						if(vt.Key.Marked) (vt.Value as BaseVisualThing).Rebuild();
				}
				else
				{
					// Things depend on the sector they are in and because we can't
					// easily determine which ones changed, we dispose all things
					foreach(KeyValuePair<Thing, VisualThing> vt in allthings)
						vt.Value.Dispose();
					
					// Apply new lists
					allthings = new Dictionary<Thing, VisualThing>(allthings.Count);
				}
				
				// Clear visibility collections
				visiblesectors.Clear();
				visibleblocks.Clear();
				visiblegeometry.Clear();
				visiblethings.Clear();
				
				// Make new blockmap
				if(sectorsmarked || General.Map.UndoRedo.PopulationChanged)
					FillBlockMap();
				
				// Visibility culling (this re-creates the needed resources)
				DoCulling();
			}
			
			// Determine what we're aiming at now
			PickTarget();
		}
		
		// When copying (or cutting): the selected things, or the thing we are aiming at, are copied
		public override bool OnCopyBegin()
		{
			PickTargetUnlocked();
			List<Thing> things = GetSelectedThings();
			if(things.Count == 0) return false;

			// Mark the things for copying
			General.Map.Map.ClearAllMarks(false);
			foreach(Thing t in things) t.Marked = true;
			List<Thing> marked = General.Map.Map.GetMarkedThings(true);

			// The middle of the things
			Vector2D center = new Vector2D(0.0f, 0.0f);
			foreach(Thing t in marked)
				center += new Vector2D(t.Position.x, t.Position.y);
			center /= (float)marked.Count;

			// Remember how the things are placed around the view, so they can be pasted the same way
			float camangle = General.Map.VisualCamera.AngleXY;
			Vector3D campos = General.Map.VisualCamera.Position;
			Vector2D campos2d = new Vector2D(campos.x, campos.y);
			VisualThingClipboard clip = new VisualThingClipboard();
			foreach(Thing t in marked)
			{
				VisualThingClipboard.Item item = new VisualThingClipboard.Item();
				Vector2D pos = new Vector2D(t.Position.x, t.Position.y);
				item.type = t.Type;
				item.originalxy = pos;
				item.centeroffset = RotateVector(pos - center, -camangle);
				item.viewoffset = RotateVector(pos - campos2d, -camangle);
				item.anglerel = t.Angle - camangle;

				float basez = t.Position.z;
				if(VisualThingExists(t))
					basez = (GetVisualThing(t) as BaseVisualThing).WorldBaseZ;
				else if(t.Sector != null)
					basez += t.Sector.FloorHeight;
				item.heightdiff = basez - campos.z;

				clip.items.Add(item);
			}

			BuilderPlug.Me.VisualClipboard = clip;
			return true;
		}

		// When the copy is done. If this is a cut, the delete that follows must only delete the things.
		public override void OnCopyEnd()
		{
			thingsonlydelete = true;
		}

		// When pasting: only things that were copied in visual mode can be pasted
		public override bool OnPasteBegin(PasteOptions options)
		{
			if(BuilderPlug.Me.VisualClipboard == null)
			{
				General.Interface.DisplayStatus(StatusType.Warning, "Nothing to paste. Copy or cut things in visual mode first.");
				return false;
			}

			return true;
		}

		// When the things were pasted (they are marked), this places them around the view
		public override void OnPasteEnd(PasteOptions options)
		{
			VisualThingClipboard clip = BuilderPlug.Me.VisualClipboard;
			List<Thing> pasted = General.Map.Map.GetMarkedThings(true);
			int outside = 0;
			bool placed = false;

			// Do the pasted things match what was copied?
			bool matches = (clip != null) && (clip.items.Count == pasted.Count);
			for(int i = 0; matches && (i < pasted.Count); i++)
			{
				VisualThingClipboard.Item item = clip.items[i];
				matches = (pasted[i].Type == item.type) &&
						  (Math.Abs(pasted[i].Position.x - item.originalxy.x) < 1.0f) &&
						  (Math.Abs(pasted[i].Position.y - item.originalxy.y) < 1.0f);
			}

			if(matches)
			{
				float camangle = General.Map.VisualCamera.AngleXY;
				Vector3D campos = General.Map.VisualCamera.Position;
				Vector2D campos2d = new Vector2D(campos.x, campos.y);

				// Are we looking at a floor or ceiling? Then find where we look at it.
				PickTarget();
				bool onflat = false;
				Vector2D anchor = new Vector2D(0.0f, 0.0f);
				BaseVisualGeometrySector flat = (target.picked as BaseVisualGeometrySector);
				if((flat != null) && ((flat is VisualFloor) || (flat is VisualCeiling)))
				{
					// Where the line of sight crosses the height of the floor (or ceiling)
					float planez = (flat is VisualFloor) ? flat.Sector.Sector.FloorHeight : flat.Sector.Sector.CeilHeight;
					Vector3D dir = General.Map.VisualCamera.Target - campos;
					if(Math.Abs(dir.z) > 0.0001f)
					{
						float u = (planez - campos.z) / dir.z;
						if(u > 0.0f)
						{
							anchor = new Vector2D(campos.x + dir.x * u, campos.y + dir.y * u);
							onflat = true;
						}
					}
				}

				for(int i = 0; i < pasted.Count; i++)
				{
					VisualThingClipboard.Item item = clip.items[i];
					bool inside;
					if(onflat)
					{
						// Same layout around the point we look at, turned along with the view. Heights are kept.
						Vector2D xy = anchor + RotateVector(item.centeroffset, camangle);
						inside = PlacePastedThing(pasted[i], xy, false, 0.0f, item.anglerel + camangle);
					}
					else
					{
						// Same distance, direction and height from the view as when it was copied
						Vector2D xy = campos2d + RotateVector(item.viewoffset, camangle);
						inside = PlacePastedThing(pasted[i], xy, true, campos.z + item.heightdiff, item.anglerel + camangle);
					}

					if(!inside) outside++;
				}

				placed = true;
			}

			// Show the new things
			General.Map.IsChanged = true;
			General.Map.ThingsFilter.Update();
			RefreshThings();

			if(!placed)
				General.Interface.DisplayStatus(StatusType.Warning, "Pasted " + pasted.Count + " things at their original positions.");
			else if(outside > 0)
				General.Interface.DisplayStatus(StatusType.Warning, "Pasted " + pasted.Count + " things, " + outside + " of them outside the map.");
			else
				General.Interface.DisplayStatus(StatusType.Action, "Pasted " + pasted.Count + (pasted.Count == 1 ? " thing." : " things."));
		}

		// Mouse moves
		public override void OnMouseMove(MouseEventArgs e)
		{
			base.OnMouseMove(e);
			GetTargetEventReceiver(true).OnMouseMove(e);
		}
		
		// Undo performed
		public override void OnUndoEnd()
		{
			base.OnUndoEnd();
			RebuildSelectedObjectsList();
			
			// We can't group with this undo level anymore
			lastundogroup = UndoGroup.None;
		}
		
		// Redo performed
		public override void OnRedoEnd()
		{
			base.OnRedoEnd();
			RebuildSelectedObjectsList();
            if(enhancedpreview != null) lastundogroup = UndoGroup.None;
		}
		
		#endregion

		#region ================== Action Assist

		// Because some actions can only be called on a single (the targeted) object because
		// they show a dialog window or something, these functions help applying the result
		// to all compatible selected objects.
		
        private void ApplyOffsetAction(List<IVisualEventReceiver> objs, int dx, int dy)
        {
            bool enhanced = objs.Exists(delegate(IVisualEventReceiver o) { return o is EnhancedEditTarget; });
            foreach(IVisualEventReceiver obj in objs)
            {
                BaseVisualGeometrySidedef side = obj as BaseVisualGeometrySidedef;
                if(enhanced && side != null && ClaimEnhancedEdit(side.Sidedef, EnhancedEditTarget.Offset) == 0)
                    continue;
                obj.OnChangeTextureOffset(dx, dy);
            }
        }

		// Apply texture offsets
		public void ApplyTextureOffsetChange(int dx, int dy)
		{
			Dictionary<Sidedef, int> donesides = new Dictionary<Sidedef, int>(selectedobjects.Count);
			List<IVisualEventReceiver> objs = GetSelectedObjects(false, true, false);
			foreach(IVisualEventReceiver i in objs)
			{
				if(i is BaseVisualGeometrySidedef)
				{
					if(!donesides.ContainsKey((i as BaseVisualGeometrySidedef).Sidedef))
					{
						i.OnChangeTextureOffset(dx, dy);
						donesides.Add((i as BaseVisualGeometrySidedef).Sidedef, 0);
					}
				}
			}
		}

		// Apply upper unpegged flag
		public void ApplyUpperUnpegged(bool set)
		{
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs)
			{
				i.ApplyUpperUnpegged(set);
			}
		}

		// Apply lower unpegged flag
		public void ApplyLowerUnpegged(bool set)
		{
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs)
			{
				i.ApplyLowerUnpegged(set);
			}
		}

		// Apply texture change
		public void ApplySelectTexture(string texture, bool flat)
		{
			List<IVisualEventReceiver> objs;
			
			if(General.Map.Config.MixTexturesFlats)
			{
				// Apply on all compatible types
				objs = GetSelectedObjects(true, true, false);
			}
			else
			{
				// We don't want to mix textures and flats, so apply only on the appropriate type
				objs = GetSelectedObjects(flat, !flat, false);
			}
			
			foreach(IVisualEventReceiver i in objs)
			{
				i.ApplyTexture(texture);
			}
		}

		// This returns all selected objects
		internal List<IVisualEventReceiver> GetSelectedObjects(bool includesectors, bool includesidedefs, bool includethings)
		{
			List<IVisualEventReceiver> objs = new List<IVisualEventReceiver>();
			foreach(IVisualEventReceiver i in selectedobjects)
			{
				if((i is BaseVisualGeometrySector) && includesectors) objs.Add(i);
				else if((i is BaseVisualGeometrySidedef) && includesidedefs) objs.Add(i);
				else if((i is BaseVisualThing) && includethings) objs.Add(i);
                else if(i is EnhancedEditTarget && (((EnhancedEditTarget)i).IsWall ? includesidedefs : includesectors))
                    objs.Add(i);
			}

			// Add highlight?
			if(selectedobjects.Count == 0)
			{
				IVisualEventReceiver i = (IVisualEventReceiver)EnhancedTarget ?? (target.picked as IVisualEventReceiver);
				if((i is BaseVisualGeometrySector) && includesectors) objs.Add(i);
				else if((i is BaseVisualGeometrySidedef) && includesidedefs) objs.Add(i);
				else if((i is BaseVisualThing) && includethings) objs.Add(i);
                else if(i is EnhancedEditTarget && (((EnhancedEditTarget)i).IsWall ? includesidedefs : includesectors))
                    objs.Add(i);
			}

			return objs;
		}

		// This returns all selected sectors, no doubles
		public List<Sector> GetSelectedSectors()
		{
			Dictionary<Sector, int> added = new Dictionary<Sector, int>();
			List<Sector> sectors = new List<Sector>();
			foreach(IVisualEventReceiver i in selectedobjects)
			{
				if(i is BaseVisualGeometrySector)
				{
					Sector s = (i as BaseVisualGeometrySector).Sector.Sector;
					if(!added.ContainsKey(s))
					{
						sectors.Add(s);
						added.Add(s, 0);
					}
				}
			}

			// Add highlight?
			if((selectedobjects.Count == 0) && (target.picked is BaseVisualGeometrySector))
			{
				Sector s = (target.picked as BaseVisualGeometrySector).Sector.Sector;
				if(!added.ContainsKey(s))
					sectors.Add(s);
			}
			
			return sectors;
		}

		// This returns all selected linedefs, no doubles
		public List<Linedef> GetSelectedLinedefs()
		{
			Dictionary<Linedef, int> added = new Dictionary<Linedef, int>();
			List<Linedef> linedefs = new List<Linedef>();
			foreach(IVisualEventReceiver i in selectedobjects)
			{
				if(i is BaseVisualGeometrySidedef)
				{
					Linedef l = (i as BaseVisualGeometrySidedef).Sidedef.Line;
					if(!added.ContainsKey(l))
					{
						linedefs.Add(l);
						added.Add(l, 0);
					}
				}
			}

			// Add highlight?
			if((selectedobjects.Count == 0) && (target.picked is BaseVisualGeometrySidedef))
			{
				Linedef l = (target.picked as BaseVisualGeometrySidedef).Sidedef.Line;
				if(!added.ContainsKey(l))
					linedefs.Add(l);
			}

			return linedefs;
		}

		// This returns all selected sidedefs, no doubles
		public List<Sidedef> GetSelectedSidedefs()
		{
			Dictionary<Sidedef, int> added = new Dictionary<Sidedef, int>();
			List<Sidedef> sidedefs = new List<Sidedef>();
			foreach(IVisualEventReceiver i in selectedobjects)
			{
				if(i is BaseVisualGeometrySidedef)
				{
					Sidedef sd = (i as BaseVisualGeometrySidedef).Sidedef;
					if(!added.ContainsKey(sd))
					{
						sidedefs.Add(sd);
						added.Add(sd, 0);
					}
				}
			}

			// Add highlight?
			if((selectedobjects.Count == 0) && (target.picked is BaseVisualGeometrySidedef))
			{
				Sidedef sd = (target.picked as BaseVisualGeometrySidedef).Sidedef;
				if(!added.ContainsKey(sd))
					sidedefs.Add(sd);
			}

			return sidedefs;
		}

		// This returns all selected things, no doubles
		public List<Thing> GetSelectedThings()
		{
			Dictionary<Thing, int> added = new Dictionary<Thing, int>();
			List<Thing> things = new List<Thing>();
			foreach(IVisualEventReceiver i in selectedobjects)
			{
				if(i is BaseVisualThing)
				{
					Thing t = (i as BaseVisualThing).Thing;
					if(!added.ContainsKey(t))
					{
						things.Add(t);
						added.Add(t, 0);
					}
				}
			}

			// Add highlight?
			if((selectedobjects.Count == 0) && (target.picked is BaseVisualThing))
			{
				Thing t = (target.picked as BaseVisualThing).Thing;
				if(!added.ContainsKey(t))
					things.Add(t);
			}

			return things;
		}
		
		// This returns the IVisualEventReceiver on which the action must be performed
		private IVisualEventReceiver GetTargetEventReceiver(bool targetonly)
		{
            // Resolve transient preview geometry to its persistent authoring target.
            EnhancedEditTarget enhanced = EnhancedTarget;
            if(enhanced != null)
            {
                if(singleselection || enhanced.Selected || targetonly || selectedobjects.Count == 0) return enhanced;
                return selectedobjects[0];
            }
            if(target.picked is EnhancedPreviewGeometry) return new NullVisualEventReceiver();
			if(target.picked != null)
			{
				if(singleselection || target.picked.Selected || targetonly)
				{
					return (IVisualEventReceiver)target.picked;
				}
				else if(selectedobjects.Count > 0)
				{
					return selectedobjects[0];
				}
				else
				{
					return (IVisualEventReceiver)target.picked;
				}
			}
			else
			{
				return new NullVisualEventReceiver();
			}
		}
		
		#endregion

		#region ================== Actions

		[BeginAction("clearselection", BaseAction = true)]
		public void ClearSelection()
        {
            if(enhancedpreview != null)
            {
                enhancedpreview.ClearSelection();
                lastundogroup = UndoGroup.None;
            }
			selectedobjects = new List<IVisualEventReceiver>();
			
			foreach(KeyValuePair<Sector, VisualSector> vs in allsectors)
			{
				BaseVisualSector bvs = (BaseVisualSector)vs.Value;
				if(bvs.Floor != null) bvs.Floor.Selected = false;
				if(bvs.Ceiling != null) bvs.Ceiling.Selected = false;
				foreach(Sidedef sd in vs.Key.Sidedefs)
				{
					List<VisualGeometry> sidedefgeos = bvs.GetSidedefGeometry(sd);
					foreach(VisualGeometry sdg in sidedefgeos)
					{
						sdg.Selected = false;
					}
				}
			}

			foreach(KeyValuePair<Thing, VisualThing> vt in allthings)
			{
				BaseVisualThing bvt = (BaseVisualThing)vt.Value;
				bvt.Selected = false;
			}
		}

		[BeginAction("visualselect", BaseAction = true)]
		public void BeginSelect()
		{
			PreActionNoChange();
			PickTargetUnlocked();
			GetTargetEventReceiver(true).OnSelectBegin();
			PostAction();
		}

		[EndAction("visualselect", BaseAction = true)]
		public void EndSelect()
		{
			//PreActionNoChange();
			GetTargetEventReceiver(true).OnSelectEnd();
			Renderer.ShowSelection = true;
			Renderer.ShowHighlight = true;
			PostAction();
		}

		[BeginAction("visualedit", BaseAction = true)]
		public void BeginEdit()
		{
			draggingthing = null;
			editpresscount++;
			PreAction(UndoGroup.None);

			// Keep aiming at a thing while the edit button is held, so it can be dragged
			if(target.picked is BaseVisualThing) LockTarget();

			GetTargetEventReceiver(false).OnEditBegin();
			PostAction();
		}

		[EndAction("visualedit", BaseAction = true)]
		public void EndEdit()
		{
			PreActionNoChange();

			if(draggingthing != null)
			{
				// A thing was dragged, so don't open the edit dialog
				draggingthing.EndDrag();
				draggingthing = null;
			}
			else
			{
				GetTargetEventReceiver(false).OnEditEnd();
			}

			UnlockTarget();
			PostAction();
		}

		[BeginAction("raisesector8")]
		public void RaiseSector8()
		{
			PreAction(UndoGroup.SectorHeightChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnChangeTargetHeight(8);
			PostAction();
		}

		[BeginAction("lowersector8")]
		public void LowerSector8()
		{
			PreAction(UndoGroup.SectorHeightChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnChangeTargetHeight(-8);
			PostAction();
		}

		[BeginAction("raisesector1")]
		public void RaiseSector1()
		{
			PreAction(UndoGroup.SectorHeightChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnChangeTargetHeight(1);
			PostAction();
		}
		
		[BeginAction("lowersector1")]
		public void LowerSector1()
		{
			PreAction(UndoGroup.SectorHeightChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnChangeTargetHeight(-1);
			PostAction();
		}

		[BeginAction("showvisualthings")]
		public void ShowVisualThings()
		{
			BuilderPlug.Me.ShowVisualThings++;
			if(BuilderPlug.Me.ShowVisualThings > 2) BuilderPlug.Me.ShowVisualThings = 0;
		}

		[BeginAction("raisebrightness8")]
		public void RaiseBrightness8()
		{
			PreAction(UndoGroup.SectorBrightnessChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnChangeTargetBrightness(true);
			PostAction();
		}

		[BeginAction("lowerbrightness8")]
		public void LowerBrightness8()
		{
			PreAction(UndoGroup.SectorBrightnessChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnChangeTargetBrightness(false);
			PostAction();
		}

		[BeginAction("movetextureleft")]
		public void MoveTextureLeft1()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, -1, 0);
			PostAction();
		}

		[BeginAction("movetextureright")]
		public void MoveTextureRight1()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, 1, 0);
			PostAction();
		}

		[BeginAction("movetextureup")]
		public void MoveTextureUp1()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, 0, -1);
			PostAction();
		}

		[BeginAction("movetexturedown")]
		public void MoveTextureDown1()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, 0, 1);
			PostAction();
		}

		[BeginAction("movetextureleft8")]
		public void MoveTextureLeft8()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, -8, 0);
			PostAction();
		}

		[BeginAction("movetextureright8")]
		public void MoveTextureRight8()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, 8, 0);
			PostAction();
		}

		[BeginAction("movetextureup8")]
		public void MoveTextureUp8()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, 0, -8);
			PostAction();
		}

		[BeginAction("movetexturedown8")]
		public void MoveTextureDown8()
		{
			PreAction(UndoGroup.TextureOffsetChange);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			ApplyOffsetAction(objs, 0, 8);
			PostAction();
		}

		[BeginAction("textureselect")]
		public void TextureSelect()
		{
			PreAction(UndoGroup.None);
			renderer.SetCrosshairBusy(true);
			General.Interface.RedrawDisplay();
			GetTargetEventReceiver(false).OnSelectTexture();
			UpdateChangedObjects();
			renderer.SetCrosshairBusy(false);
			PostAction();
		}

		[BeginAction("texturecopy")]
		public void TextureCopy()
		{
			PreActionNoChange();
			GetTargetEventReceiver(false).OnCopyTexture();
			PostAction();
		}

		[BeginAction("texturepaste")]
		public void TexturePaste()
		{
			PreAction(UndoGroup.None);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnPasteTexture();
			PostAction();
		}

        // [villsa start]
        [BeginAction("lightcopy")]
        public void LightCopy()
        {
            PreActionNoChange();
            GetTargetEventReceiver(false).OnCopyLight();
            PostAction();
        }

        [BeginAction("lightpaste")]
        public void LightPaste()
        {
            PreAction(UndoGroup.None);
            List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
            foreach (IVisualEventReceiver i in objs) i.OnPasteLight();
            PostAction();
        }
        // [villsa end]

		[BeginAction("visualautoalignx")]
		public void TextureAutoAlignX() { AutoAlign(true); }

		[BeginAction("visualautoaligny")]
		public void TextureAutoAlignY() { AutoAlign(false); }

		private void AutoAlign(bool horizontal)
		{
			PreAction(UndoGroup.None);
			try
			{
				renderer.SetCrosshairBusy(true);
				General.Interface.RedrawDisplay();
				GetTargetEventReceiver(false).OnTextureAlign(horizontal, !horizontal);
				UpdateChangedObjects();
			}
			finally
			{
				renderer.SetCrosshairBusy(false);
				PostAction();
			}
		}

		[BeginAction("toggleupperunpegged")]
		public void ToggleUpperUnpegged()
		{
			PreAction(UndoGroup.None);
			GetTargetEventReceiver(false).OnToggleUpperUnpegged();
			PostAction();
		}

		[BeginAction("togglelowerunpegged")]
		public void ToggleLowerUnpegged()
		{
			PreAction(UndoGroup.None);
			GetTargetEventReceiver(false).OnToggleLowerUnpegged();
			PostAction();
		}

		[BeginAction("togglegravity")]
		public void ToggleGravity()
		{
			BuilderPlug.Me.UseGravity = !BuilderPlug.Me.UseGravity;
			string onoff = BuilderPlug.Me.UseGravity ? "ON" : "OFF";
			General.Interface.DisplayStatus(StatusType.Action, "Gravity is now " + onoff + ".");
		}


        [BeginAction("togglelightonly")]
        public void ToggleLightOnly()
        {
            renderer.ShowLightOnly = !renderer.ShowLightOnly;
            string onoff = renderer.ShowLightOnly ? "ON" : "OFF";
            General.Interface.DisplayStatus(StatusType.Action, "Lighting only is now " + onoff + ".");
        }
		
		[BeginAction("togglehighlight")]
		public void ToggleHighlight()
		{
			BuilderPlug.Me.UseHighlight = !BuilderPlug.Me.UseHighlight;
			string onoff = BuilderPlug.Me.UseHighlight ? "ON" : "OFF";
			General.Interface.DisplayStatus(StatusType.Action, "Highlight is now " + onoff + ".");
		}
		
		[BeginAction("resettexture")]
		public void ResetTexture()
		{
			PreAction(UndoGroup.None);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnResetTextureOffset();
			PostAction();
		}

		[BeginAction("floodfilltextures")]
		public void FloodfillTextures()
		{
			PreAction(UndoGroup.None);
			GetTargetEventReceiver(false).OnTextureFloodfill();
			PostAction();
		}

		[BeginAction("texturecopyoffsets")]
		public void TextureCopyOffsets()
		{
			PreActionNoChange();
			GetTargetEventReceiver(false).OnCopyTextureOffsets();
			PostAction();
		}

		[BeginAction("texturepasteoffsets")]
		public void TexturePasteOffsets()
		{
			PreAction(UndoGroup.None);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnPasteTextureOffsets();
			PostAction();
		}

		[BeginAction("copyproperties")]
		public void CopyProperties()
		{
			PreActionNoChange();
			GetTargetEventReceiver(false).OnCopyProperties();
			PostAction();
		}

		[BeginAction("pasteproperties")]
		public void PasteProperties()
		{
			PreAction(UndoGroup.None);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnPasteProperties();
			PostAction();
		}
		
		[BeginAction("insertitem", BaseAction = true)]
		public void Insert()
		{
			PreAction(UndoGroup.None);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);
			foreach(IVisualEventReceiver i in objs) i.OnInsert();
			PostAction();
		}

		[BeginAction("deleteitem", BaseAction = true)]
		public void Delete()
		{
			PreAction(UndoGroup.None);
			List<IVisualEventReceiver> objs = GetSelectedObjects(true, true, true);

			// When cutting, only the things are removed (not the textures of selected walls)
			if(thingsonlydelete) objs = objs.FindAll(delegate(IVisualEventReceiver i) { return (i is BaseVisualThing); });
			thingsonlydelete = false;

			thingsdeleted = false;
			foreach(IVisualEventReceiver i in objs) i.OnDelete();

			// Things were removed from the map, so the visual things must be remade
			if(thingsdeleted)
			{
				thingsdeleted = false;
				General.Map.IsChanged = true;
				General.Map.ThingsFilter.Update();
				RefreshThings();
			}

			PostAction();
		}
		
		#endregion
	}

	// This remembers how things were placed around the view when they were copied in visual mode
	internal class VisualThingClipboard
	{
		public class Item
		{
			public int type;				// To check that the pasted thing is the copied thing
			public Vector2D originalxy;		// Where the thing was on the map
			public Vector2D centeroffset;	// Position from the middle of the group, as seen from the view direction
			public Vector2D viewoffset;		// Position from the camera, as seen from the view direction
			public float heightdiff;		// Height of the thing base above the camera
			public float anglerel;			// Angle of the thing minus the view angle
		}

		public List<Item> items = new List<Item>();
	}
}
