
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
using System.Drawing;
using System.ComponentModel;
using SlimDX;
using CodeImp.DoomBuilder.Geometry;
using SlimDX.Direct3D9;
using CodeImp.DoomBuilder.Data;
using CodeImp.DoomBuilder.VisualModes;
using CodeImp.DoomBuilder.Map;
using CodeImp.DoomBuilder.IO;   // villsa

#endregion

namespace CodeImp.DoomBuilder.Rendering
{
	internal sealed class Renderer3D : Renderer, IRenderer3D
	{
		#region ================== Constants

		private const int RENDER_PASSES = 4;
		private const float PROJ_NEAR_PLANE = 1f;
		private const float CROSSHAIR_SCALE = 0.06f;
		private const float FOG_RANGE = 0.9f;
		
		#endregion

		#region ================== Variables

		// Matrices
		private Matrix projection;
		private Matrix view3d;
		private Matrix billboard;
		private Matrix worldviewproj;
		private Matrix view2d;
		private Matrix world;
		private Vector3D cameraposition;
        private float skyturn, skypitch;
        private bool useworldfog;
        private double cloudlast = -1, cloudx, cloudy;
        private SkyDefs.Definition clouddefinition;
        private double thunderremaining = 180;
        private int lightningcounter;
        private readonly Random thunderrandom = new Random();
        private readonly Dictionary<string, ImageData> skypictures = new Dictionary<string, ImageData>(StringComparer.OrdinalIgnoreCase);
        private DataManager skypictureowner;
        private Texture firetexture;
        private byte[] firepixels;
        private readonly int[] fireupload = new int[64];
        private SkyDefs.Definition firedefinition;
        private DataManager fireowner;
        private double firelast;
        private int firerandom;
        private static readonly byte[] firerandomtable = {
			0,   8, 109, 220, 222, 241, 149, 107,  75, 248, 254, 140,  16,  66,
			74,  21, 211,  47,  80, 242, 154,  27, 205, 128, 161,  89,  77,  36,
			95, 110,  85,  48, 212, 140, 211, 249,  22,  79, 200,  50,  28, 188,
			52, 140, 202, 120,  68, 145,  62,  70, 184, 190,  91, 197, 152, 224,
			149, 104,  25, 178, 252, 182, 202, 182, 141, 197,   4,  81, 181, 242,
			145,  42,  39, 227, 156, 198, 225, 193, 219,  93, 122, 175, 249,   0,
			175, 143,  70, 239,  46, 246, 163,  53, 163, 109, 168, 135,   2, 235,
			25,  92,  20, 145, 138,  77,  69, 166,  78, 176, 173, 212, 166, 113,
			94, 161,  41,  50, 239,  49, 111, 164,  70,  60,   2,  37, 171,  75,
			136, 156,  11,  56,  42, 146, 138, 229,  73, 146,  77,  61,  98, 196,
			135, 106,  63, 197, 195,  86,  96, 203, 113, 101, 170, 247, 181, 113,
			80, 250, 108,   7, 255, 237, 129, 226,  79, 107, 112, 166, 103, 241,
			24, 223, 239, 120, 198,  58,  60,  82, 128,   3, 184,  66, 143, 224,
			145, 224,  81, 206, 163,  45,  63,  90, 168, 114,  59,  33, 159,  95,
			28, 139, 123,  98, 125, 196,  15,  70, 194, 253,  54,  14, 109, 226,
			71,  17, 161,  93, 186,  87, 244, 138,  20,  52, 123, 251,  26,  36,
			17,  46,  52, 231, 232,  76,  31, 221,  84,  37, 216, 165, 212, 106,
			197, 242,  98,  43,  39, 175, 254, 145, 190,  84, 118, 222, 187, 136,
			120, 163, 236, 249
		        };

        private void ClearFireSky()
        {
            if(firetexture != null) firetexture.Dispose();
            firetexture = null;
            firepixels = null;
            firedefinition = null;
            fireowner = null;
        }


        private void ClearSkyPictures()
        {
            ClearFireSky();
            foreach(ImageData image in skypictures.Values) if(image != null) image.Dispose();
            skypictures.Clear();
            skypictureowner = null;
        }

        // Sky pictures are standalone WAD lumps, not wall textures or flats.
        private sealed class SkyPictureImage : ImageData
        {
            private readonly byte[] bytes;
            internal SkyPictureImage(string name, byte[] bytes)
            {
                this.bytes = bytes;
                SetName(name);
                AllowUnload = false;
                // Sky pictures retain their original RGB values, including pure black.
                UseColorCorrection = false;
                MipMapLevels = 1;
                scale.x = scale.y = 1f;
            }
            protected override void LocalLoadImage()
            {
                using(MemoryStream stream = new MemoryStream(bytes))
                using(Image source = Image.FromStream(stream))
                {
                    bitmap = new Bitmap(source);
                }
                base.LocalLoadImage();
            }
        }

        private ImageData GetSkyPicture(string name)
        {
            DataManager data = General.Map.Data;
            if(skypictureowner != data)
            {
                ClearSkyPictures();
                skypictureowner = data;
            }
            ImageData image;
            if(skypictures.TryGetValue(name, out image)) return image;
            try
            {
                string source;
                byte[] bytes = General.Map.GetGlobalLumpData(name, out source);
                if(bytes != null && bytes.Length > 0)
                {
                    image = new SkyPictureImage(name, bytes);
                    try { image.LoadImage(); }
                    catch { image.Dispose(); throw; }
                    skypictures[name] = image;
                    return image;
                }
            }
            catch(Exception e)
            {
                General.WriteLogLine("Unable to load sky picture '" + name + "': " + e.Message);
            }
            if(data.GetTextureExists(name)) return data.GetTextureImage(name);
            if(data.GetFlatExists(name)) return data.GetFlatImage(name);
            General.WriteLogLine("Sky picture not found or unreadable: " + name);
            skypictures[name] = null;
            return null;
        }
		private int shaderpass;
		
		// Options

        private bool showlightonly; // villsa
		
		// Window size
		private Size windowsize;
		
		// Frustum
		private ProjectedFrustum2D frustum;
		
		// Thing cage
		private const int THING_CAGE_ALPHA = 128;	// Opacity of the thing wireframe (0-255) when not highlighted or selected
		private VertexBuffer thingcage;
		private bool renderthingcages;

        // villsa 9/15/11 (builder64) thing arrows
        private VertexBuffer thingarrow;

		// Wireframe of pick-only geometry (BLANK walls, sky planes): pairs of vertices, one line per pair
		private const float WIREFRAME_DEPTH_BIAS = -0.00005f;	// Pulls the lines slightly towards the camera, so they don't flicker on the surfaces they lie on
		private List<WorldVertex> wirelines = new List<WorldVertex>();
		private readonly List<WorldVertex> editlines = new List<WorldVertex>();
		private VertexBuffer wirebuffer;
		private int wirebuffercapacity;
		
		// Crosshair
		private FlatVertex[] crosshairverts;
		private bool crosshairbusy;

		// Highlighting
		private IVisualPickable highlighted;
		private float highlightglow;
		private float highlightglowinv;
		private ColorImage highlightimage;
		private ColorImage selectionimage;
		private bool showselection;
        public bool ShowSkyAndFog { get; set; }
        public bool CleanView { get; set; }
		private bool showhighlight;
		
		// Geometry to be rendered.
		// Each Dictionary in the array is a render pass.
		// Each BinaryHeap in the Dictionary contains all geometry that needs
		// to be rendered with the associated ImageData.
		// The BinaryHeap sorts the geometry by sector to minimize stream switchs.
		private Dictionary<ImageData, BinaryHeap<VisualGeometry>>[] geometry;

		// Things to be rendered.
		// Each Dictionary in the array is a render pass.
		// Each VisualThing is inserted in the Dictionary by their texture image.
		private Dictionary<ImageData, List<VisualThing>>[] things;

		// Things to be rendered, sorted by distance from camera
		private BinaryHeap<VisualThing> thingsbydistance;

		// Collections that are reused from frame to frame, to avoid creating new ones every frame
		private Stack<BinaryHeap<VisualGeometry>> geometryheappool = new Stack<BinaryHeap<VisualGeometry>>();
		private Stack<List<VisualThing>> thinglistpool = new Stack<List<VisualThing>>();

		#endregion

		#region ================== Properties

		public ProjectedFrustum2D Frustum2D { get { return frustum; } }
		public bool DrawThingCages { get { return renderthingcages; } set { renderthingcages = value; } }
		public new bool FullBrightness { get { return Renderer.FullBrightness; } set { Renderer.FullBrightness = value; } }
		public bool ShowSelection { get { return showselection; } set { showselection = value; } }
		public bool ShowHighlight { get { return showhighlight; } set { showhighlight = value; } }
        public bool ShowLightOnly { get { return showlightonly; } set { showlightonly = value; } }  // villsa
		
		#endregion

		#region ================== Constructor / Disposer

		// Constructor
		internal Renderer3D(D3DDevice graphics) : base(graphics)
		{
			// Initialize
			CreateProjection();
			CreateMatrices2D();
			SetupThingCage();
            SetupThingArrow();  // villsa
			SetupTextures();
			renderthingcages = true;
            ShowSkyAndFog = true;
			showselection = true;
			showhighlight = true;
			
			// Dummy frustum
			frustum = new ProjectedFrustum2D(new Vector2D(), 0.0f, 0.0f, PROJ_NEAR_PLANE,
				General.Settings.ViewDistance, Angle2D.DegToRad((float)General.Settings.VisualFOV));

			// We have no destructor
			GC.SuppressFinalize(this);
		}

		// Disposer
		internal override void Dispose()
		{
			// Not already disposed?
			if(!isdisposed)
			{
				// Clean up
                ClearSkyPictures();
				if(thingcage != null) thingcage.Dispose();
                if (thingarrow != null) thingarrow.Dispose();   // villsa 9/15/11
				if(wirebuffer != null) wirebuffer.Dispose();
				if(selectionimage != null) selectionimage.Dispose();
				if(highlightimage != null) highlightimage.Dispose();
				thingcage = null;
                thingarrow = null;  // villsa 9/15/11
				wirebuffer = null;
				wirebuffercapacity = 0;
				selectionimage = null;
				highlightimage = null;
				
				// Done
				base.Dispose();
			}
		}

		#endregion

		#region ================== Management

		// This is called before a device is reset
		// (when resized or display adapter was changed)
		public override void UnloadResource()
		{
            ClearSkyPictures();
			crosshairverts = null;
			if(thingcage != null) thingcage.Dispose();
            if (thingarrow != null) thingarrow.Dispose();   // villsa 9/15/11
			if(wirebuffer != null) wirebuffer.Dispose();
			if(selectionimage != null) selectionimage.Dispose();
			if(highlightimage != null) highlightimage.Dispose();
			thingcage = null;
            thingarrow = null;  // villsa 9/15/11
			wirebuffer = null;
			wirebuffercapacity = 0;
			selectionimage = null;
			highlightimage = null;
		}
		
		// This is called resets when the device is reset
		// (when resized or display adapter was changed)
		public override void ReloadResource()
		{
			// The size of the display changed, so the projection must follow it or the
			// view gets stretched (pixels must stay square)
			UpdateProjection();
			CreateMatrices2D();
			SetupThingCage();
            SetupThingArrow();  // villsa
			SetupTextures();
		}

		// This makes screen vertices for display
		private void CreateCrosshairVerts(Size texturesize)
		{
			// Determine coordinates
			float width = (float)windowsize.Width;
			float height = (float)windowsize.Height;
			float size = (float)height * CROSSHAIR_SCALE;
			RectangleF rect = new RectangleF((width - size) / 2, (height - size) / 2, size, size);
			
			// Make vertices
			crosshairverts = new FlatVertex[4];
			crosshairverts[0].x = rect.Left;
			crosshairverts[0].y = rect.Top;
			crosshairverts[0].c = -1;
			crosshairverts[0].u = 1f / texturesize.Width;
			crosshairverts[0].v = 1f / texturesize.Height;
			crosshairverts[1].x = rect.Right;
			crosshairverts[1].y = rect.Top;
			crosshairverts[1].c = -1;
			crosshairverts[1].u = 1f - 1f / texturesize.Width;
			crosshairverts[1].v = 1f / texturesize.Height;
			crosshairverts[2].x = rect.Left;
			crosshairverts[2].y = rect.Bottom;
			crosshairverts[2].c = -1;
			crosshairverts[2].u = 1f / texturesize.Width;
			crosshairverts[2].v = 1f - 1f / texturesize.Height;
			crosshairverts[3].x = rect.Right;
			crosshairverts[3].y = rect.Bottom;
			crosshairverts[3].c = -1;
			crosshairverts[3].u = 1f - 1f / texturesize.Width;
			crosshairverts[3].v = 1f - 1f / texturesize.Height;
		}
		
		#endregion

		#region ================== Resources

		// This loads the textures for highlight and selection if we need them
		private void SetupTextures()
		{
			if(!graphics.Shaders.Enabled)
			{
				highlightimage = new ColorImage(General.Colors.Highlight, 32, 32);
				highlightimage.LoadImage();
				highlightimage.CreateTexture();
				
				selectionimage = new ColorImage(General.Colors.Selection, 32, 32);
				selectionimage.LoadImage();
				selectionimage.CreateTexture();
			}
		}

        // villsa 9/15/11
        private void SetupThingArrow()
        {
            const int totalvertices = 6;
            WorldVertex[] tv = new WorldVertex[totalvertices];

            tv[0] = new WorldVertex(0.0f, 0.0f, 0.5f);
            tv[1] = new WorldVertex(0.0f, 1.35f, 0.5f);
            tv[2] = new WorldVertex(0.0f, 1.35f, 0.5f);
            tv[3] = new WorldVertex(0.175f, 1.1f, 0.5f);
            tv[4] = new WorldVertex(0.0f, 1.35f, 0.5f);
            tv[5] = new WorldVertex(-0.175f, 1.1f, 0.5f);

            // Create vertexbuffer
            thingarrow = new VertexBuffer(General.Map.Graphics.Device, WorldVertex.Stride * totalvertices,
                                         Usage.WriteOnly | Usage.Dynamic, VertexFormat.None, Pool.Default);
            DataStream bufferstream = thingarrow.Lock(0, WorldVertex.Stride * totalvertices, LockFlags.Discard);
            bufferstream.WriteRange<WorldVertex>(tv);
            thingarrow.Unlock();
            bufferstream.Dispose();
        }
		
		// This sets up the thing cage as a wireframe box (12 edges, line list)
		private void SetupThingCage()
		{
			const int totalvertices = 24;
			WorldVertex[] tv = new WorldVertex[totalvertices];
			float x0 = -1.0f;
			float x1 = 1.0f;
			float y0 = -1.0f;
			float y1 = 1.0f;
			float z0 = 0.0f;
			float z1 = 1.0f;
			int c = -1;
			
			// Bottom rectangle
			tv[0] = new WorldVertex(x0, y0, z0, c); tv[1] = new WorldVertex(x1, y0, z0, c);
			tv[2] = new WorldVertex(x1, y0, z0, c); tv[3] = new WorldVertex(x1, y1, z0, c);
			tv[4] = new WorldVertex(x1, y1, z0, c); tv[5] = new WorldVertex(x0, y1, z0, c);
			tv[6] = new WorldVertex(x0, y1, z0, c); tv[7] = new WorldVertex(x0, y0, z0, c);
			
			// Top rectangle
			tv[8] = new WorldVertex(x0, y0, z1, c); tv[9] = new WorldVertex(x1, y0, z1, c);
			tv[10] = new WorldVertex(x1, y0, z1, c); tv[11] = new WorldVertex(x1, y1, z1, c);
			tv[12] = new WorldVertex(x1, y1, z1, c); tv[13] = new WorldVertex(x0, y1, z1, c);
			tv[14] = new WorldVertex(x0, y1, z1, c); tv[15] = new WorldVertex(x0, y0, z1, c);
			
			// Vertical edges
			tv[16] = new WorldVertex(x0, y0, z0, c); tv[17] = new WorldVertex(x0, y0, z1, c);
			tv[18] = new WorldVertex(x1, y0, z0, c); tv[19] = new WorldVertex(x1, y0, z1, c);
			tv[20] = new WorldVertex(x1, y1, z0, c); tv[21] = new WorldVertex(x1, y1, z1, c);
			tv[22] = new WorldVertex(x0, y1, z0, c); tv[23] = new WorldVertex(x0, y1, z1, c);

			// Create vertexbuffer
			thingcage = new VertexBuffer(General.Map.Graphics.Device, WorldVertex.Stride * totalvertices,
										 Usage.WriteOnly | Usage.Dynamic, VertexFormat.None, Pool.Default);
			DataStream bufferstream = thingcage.Lock(0, WorldVertex.Stride * totalvertices, LockFlags.Discard);
			bufferstream.WriteRange<WorldVertex>(tv);
			thingcage.Unlock();
			bufferstream.Dispose();
		}

		#endregion
		
		#region ================== Presentation

		// This creates the projection and applies it
		internal void CreateProjection()
		{
			UpdateProjection();
			ApplyMatrices3D();
		}

		// This calculates the projection matrix for the current size of the display
		private void UpdateProjection()
		{
			// Calculate aspect
			// (the display can have no size when the window is minimized, keep the previous projection then)
			Size displaysize = graphics.RenderTarget.ClientSize;
			if((displaysize.Width < 1) || (displaysize.Height < 1)) return;
			float aspect = (float)displaysize.Width / (float)displaysize.Height;
			
			// The DirectX PerspectiveFovRH matrix method calculates the scaling in X and Y as follows:
			// yscale = 1 / tan(fovY / 2)
			// xscale = yscale / aspect
			// The fov specified in the method is the FOV over Y, but we want the user to specify the FOV
			// over X, so calculate what it would be over Y first;
			float fov = Angle2D.DegToRad((float)General.Settings.VisualFOV);
			float reversefov = 1.0f / (float)Math.Tan(fov / 2.0f);
			float reversefovy = reversefov * aspect;
			float fovy = (float)Math.Atan(1.0f / reversefovy) * 2.0f;
			
			// Make the projection matrix
			projection = Matrix.PerspectiveFovRH(fovy, aspect, PROJ_NEAR_PLANE, General.Settings.ViewDistance);
		}
		
		// This creates matrices for a camera view
		public void PositionAndLookAt(Vector3D pos, Vector3D lookat)
		{
			Vector3D delta;
			float anglexy, anglez;
			
			// Calculate delta vector
			cameraposition = pos;
			delta = lookat - pos;
			anglexy = delta.GetAngleXY();
			anglez = delta.GetAngleZ();
            skyturn = (float)Math.Atan2(delta.y, delta.x);
            skypitch = (float)Math.Atan2(delta.z, Math.Sqrt(delta.x * delta.x + delta.y * delta.y));

			// Create frustum
			frustum = new ProjectedFrustum2D(pos, anglexy, anglez, PROJ_NEAR_PLANE,
				General.Settings.ViewDistance, Angle2D.DegToRad((float)General.Settings.VisualFOV));
			
			// Make the view matrix
			view3d = Matrix.LookAtRH(D3DDevice.V3(pos), D3DDevice.V3(lookat), new Vector3(0f, 0f, 1f));
			
			// Make the billboard matrix
			billboard = Matrix.RotationZ(anglexy + Angle2D.PI);
		}
		
		// This creates 2D view matrix
		private void CreateMatrices2D()
		{
			windowsize = graphics.RenderTarget.ClientSize;
			Matrix scaling = Matrix.Scaling((1f / (float)windowsize.Width) * 2f, (1f / (float)windowsize.Height) * -2f, 1f);
			Matrix translate = Matrix.Translation(-(float)windowsize.Width * 0.5f, -(float)windowsize.Height * 0.5f, 0f);
			view2d = Matrix.Multiply(translate, scaling);
		}
		
		// This applies the matrices
		private void ApplyMatrices3D()
		{
			worldviewproj = world * view3d * projection;
			graphics.Shaders.World3D.WorldViewProj = worldviewproj;
			graphics.Device.SetTransform(TransformState.World, world);
			graphics.Device.SetTransform(TransformState.Projection, projection);
			graphics.Device.SetTransform(TransformState.View, view3d);
		}

		// This sets the appropriate view matrix
		public void ApplyMatrices2D()
		{
			graphics.Device.SetTransform(TransformState.World, world);
			graphics.Device.SetTransform(TransformState.Projection, Matrix.Identity);
			graphics.Device.SetTransform(TransformState.View, view2d);
		}
		
		#endregion

		#region ================== Start / Finish

		// This starts rendering
		public bool Start()
		{
			// Start drawing
			if(graphics.StartRendering(true, (ShowSkyAndFog ? General.Colors.Background : new PixelColor(255, 0, 0, 0)).ToColorValue(), graphics.BackBuffer, graphics.DepthBuffer))
			{
				useworldfog = false;
				// Beginning renderstates
				graphics.Device.SetRenderState(RenderState.CullMode, Cull.None);
				graphics.Device.SetRenderState(RenderState.ZEnable, false);
				graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, false);
				graphics.Device.SetRenderState(RenderState.AlphaTestEnable, false);
				graphics.Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
				graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
				graphics.Device.SetRenderState(RenderState.FogEnable, false);
				graphics.Device.SetRenderState(RenderState.FogDensity, 1.0f);
				graphics.Device.SetRenderState(RenderState.FogColor, General.Colors.Background.ToInt());
				graphics.Device.SetRenderState(RenderState.FogStart, General.Settings.ViewDistance * FOG_RANGE);
				graphics.Device.SetRenderState(RenderState.FogEnd, General.Settings.ViewDistance);
				graphics.Device.SetRenderState(RenderState.FogTableMode, FogMode.Linear);
				graphics.Device.SetRenderState(RenderState.RangeFogEnable, false);
				graphics.Device.SetRenderState(RenderState.TextureFactor, -1);
				graphics.Shaders.World3D.SetModulateColor(-1);
				graphics.Shaders.World3D.SetHighlightColor(0);
				graphics.Shaders.World3D.SetGlowLevel(0.0f);
				graphics.Shaders.World3D.SetUVOffset(0.0f, 0.0f);

				// Texture addressing
				graphics.Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
				graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
				graphics.Device.SetSamplerState(0, SamplerState.AddressW, TextureAddress.Wrap);

				// Draw the map-wide sky before world geometry, without writing depth.
                if(ShowSkyAndFog) RenderPictureSky();

				// Matrices
				world = Matrix.Identity;
				ApplyMatrices3D();

				// Highlight
				if(General.Settings.AnimateVisualSelection)
				{
					double time = General.stopwatch.Elapsed.TotalMilliseconds;
					highlightglow = (float)Math.Sin(time / 100.0f) * 0.1f + 0.4f;
					highlightglowinv = -(float)Math.Sin(time / 100.0f) * 0.1f + 0.4f;
				}
				else
				{
					highlightglow = 0.4f;
					highlightglowinv = 0.3f;
				}
				
				// Determine shader pass to use
				if(Renderer.FullBrightness) shaderpass = 1; else shaderpass = 0;

				// Create crosshair vertices
				if(crosshairverts == null)
					CreateCrosshairVerts(new Size(General.Map.Data.Crosshair3D.Width, General.Map.Data.Crosshair3D.Height));
				
				// Ready
				return true;
			}
			else
			{
				// Can't render now
				return false;
			}
		}
		
        // XE picture skies scroll one pixel per 1/1024 turn in both axes.
        private void RenderPictureSky()
        {
            SkyDefs.Definition sky = General.Map.GetVisualSky();
            if(sky == null || sky.Void || !sky.Fire) ClearFireSky();
            if(sky == null || sky.Void || !sky.Cloud || sky.Fire) clouddefinition = null;
            if(sky == null) return;
            world = Matrix.Identity;
            ApplyMatrices2D();
            graphics.Device.SetRenderState(RenderState.ZWriteEnable, false);
            graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, true);
            DrawSkyQuad(General.Map.Data.WhiteTexture, 0, windowsize.Height, 0, 1, 0, 1, sky.BaseColor);
            float scale = windowsize.Width * projection.M11 / 320f;
            if(scale <= 0) return;
            float horizon = windowsize.Height * 0.5f;
            float shift = skypitch * (1024f / (2f * (float)Math.PI));
            if(!sky.Void && sky.Fire)
            {
                DrawFireSky(sky, scale, horizon, shift);
                // With fadeinbackground the picture is the overlay that sits lowered at the bottom of the screen,
                // in front of the fire (it is the same lowered copy that the evil sky draws at 240)
                if(sky.FadeInBackground)
                    DrawSkyPicture(sky.Pic, 240, scale, horizon, shift, false);
            }
            else if(!sky.Void && sky.Cloud)
                DrawCloudSky(sky);
            if(!sky.Void && !sky.Cloud && !sky.Fire)
            {
                // R_RenderEvilSky draws the main picture twice before the background trigger.
                // XE repeats both copies in either pitch direction to cover the viewport.
                DrawSkyPicture(sky.Pic, 128, scale, horizon, shift, true, sky.FadeInBackground);
                if(sky.FadeInBackground)
                    DrawSkyPicture(sky.Pic, 240, scale, horizon, shift, true, true);
            }
            if(!sky.Void && !sky.FadeInBackground)
                DrawSkyPicture(sky.BackPic, 170, scale, horizon, shift, false);
            graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, false);
            graphics.Device.SetRenderState(RenderState.ZWriteEnable, true);
        }

        // The original fire is a 64x64 intensity image, updated on alternate 30 Hz tics.
        private void DrawFireSky(SkyDefs.Definition sky, float scale, float horizon, float shift)
        {
            ImageData seed = GetSkyPicture("FIRE");
            if(seed == null) return;
            if(!seed.IsImageLoaded) seed.LoadImage();
            if(seed.LoadFailed || seed.Width != 64 || seed.Height != 64) return;
            double now = General.stopwatch.Elapsed.TotalSeconds;
            bool dirty = false;
            if(firepixels == null || firedefinition != sky || fireowner != General.Map.Data)
            {
                ClearFireSky();
                firedefinition = sky;
                fireowner = General.Map.Data;
                firepixels = new byte[4096];
                Bitmap bitmap = seed.GetBitmap();
                lock(bitmap)
                    for(int y = 0; y < 64; y++)
                        for(int x = 0; x < 64; x++)
                            firepixels[y * 64 + x] = bitmap.GetPixel(x, y).R;
                firelast = now;
                firerandom = 0;
                dirty = true;
            }
            int steps = (int)(Math.Min(0.25, Math.Max(0, now - firelast)) * 15);
            if(now - firelast > 0.25) firelast = now - steps / 15.0;
            for(int i = 0; i < steps; i++)
            {
                int r = firerandomtable[(++firerandom) & 255];
                for(int x = 0; x < 64; x++)
                    for(int y = 1; y < 64; y++)
                    {
                        int pixel = firepixels[y * 64 + x];
                        if(pixel == 0) firepixels[(y - 1) * 64 + x] = 0;
                        else
                        {
                            int random = firerandomtable[r];
                            r = (r + 2) & 255;
                            int dest = (x - (random & 3) + 1) & 63;
                            firepixels[(y - 1) * 64 + dest] = (byte)Math.Max(0, pixel - ((random & 1) << 4));
                        }
                    }
                firelast += 1.0 / 15;
                dirty = true;
            }
            if(firetexture == null || firetexture.Disposed)
            {
                firetexture = new Texture(graphics.Device, 64, 64, 1, Usage.None, Format.A8R8G8B8, Pool.Managed);
                dirty = true;
            }
            if(dirty)
            {
                DataRectangle rect = firetexture.LockRectangle(0, LockFlags.None);
                try
                {
                    for(int y = 0; y < 64; y++)
                    {
                        for(int x = 0; x < 64; x++)
                        {
                            int v = firepixels[y * 64 + x];
                            fireupload[x] = unchecked((int)0xff000000) | (v << 16) | (v << 8) | v;
                        }
                        rect.Data.Seek((long)y * rect.Pitch, SeekOrigin.Begin);
                        rect.Data.WriteRange(fireupload, 0, 64);
                    }
                }
                finally { firetexture.UnlockRectangle(0); }
            }

            // XE moves the fire down with pitch, without repeating it above the screen.
            DrawSkyQuad(General.Map.Data.WhiteTexture, 0, windowsize.Height, 0, 1, 0, 1, unchecked((int)0xff000000));
            float y0 = horizon + (shift - 120) * scale;
            float y1 = horizon + shift * scale;
            float top = Math.Max(0, y0), bottom = Math.Min(windowsize.Height, y1);
            if(bottom <= top) return;
            float f0 = (top - y0) / (y1 - y0), f1 = (bottom - y0) / (y1 - y0);
            float u = (160f - windowsize.Width / (2f * scale) - skyturn * 1024f / (2f * (float)Math.PI)) / 64f;
            float u2 = u + windowsize.Width / (scale * 64f);
            int c0 = FireColor(sky.HighColor, sky.LowColor, f0), c1 = FireColor(sky.HighColor, sky.LowColor, f1);
            FlatVertex[] verts = {
                new FlatVertex { x = 0, y = top, c = c0, u = u, v = f0 },
                new FlatVertex { x = windowsize.Width, y = top, c = c0, u = u2, v = f0 },
                new FlatVertex { x = 0, y = bottom, c = c1, u = u, v = f1 },
                new FlatVertex { x = windowsize.Width, y = bottom, c = c1, u = u2, v = f1 }
            };
            graphics.Device.SetTexture(0, firetexture);
            graphics.Shaders.Display2D.Texture1 = firetexture;
            graphics.Shaders.Display2D.Begin();
            graphics.Shaders.Display2D.SetSettings(1f / 64, 1f / 64, 0f, 1f, true);
            graphics.Shaders.Display2D.BeginPass(1);
            graphics.Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
            graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);
            graphics.Device.DrawUserPrimitives<FlatVertex>(PrimitiveType.TriangleStrip, 0, 2, verts);
            graphics.Shaders.Display2D.EndPass();
            graphics.Shaders.Display2D.End();
            graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
        }

        private static int FireColor(int high, int low, float f)
        {
            int result = unchecked((int)0xff000000);
            for(int shift = 0; shift <= 16; shift += 8)
            {
                int a = (high >> shift) & 255, b = (low >> shift) & 255;
                result |= (int)(a + (b - a) * f) << shift;
            }
            return result;
        }

        // Cloud projection sampled in horizontal strips, with shared perspective
        // for upward views and the original plane for downward views.
        private void DrawCloudSky(SkyDefs.Definition sky)
        {
            ImageData image = GetSkyPicture(sky.Pic);
            if(image == null) return;
            if(!image.IsImageLoaded) image.LoadImage();
            if(image.LoadFailed || image.Width <= 0 || image.Height <= 0) return;
            double now = General.stopwatch.Elapsed.TotalSeconds;
            if(clouddefinition != sky || cloudlast < 0)
            {
                clouddefinition = sky;
                cloudx = cloudy = 0;
                cloudlast = now;
                thunderremaining = 180;
                lightningcounter = 0;
            }
            double ticks = Math.Min(0.25, Math.Max(0, now - cloudlast)) * 30;
            cloudlast = now;
            // RE R_CloudThunder: six alternating transitions, timed in 60 Hz VBLs.
            if(sky.Thunder)
            {
                thunderremaining -= ticks * 2;
                while(thunderremaining <= 0)
                {
                    if(lightningcounter == 6)
                    {
                        lightningcounter = 0;
                        thunderremaining += 60 * (thunderrandom.Next(8) + 1);
                    }
                    else
                    {
                        lightningcounter++;
                        thunderremaining += thunderrandom.Next(8) + 1;
                    }
                }
            }
            int flash = sky.Thunder && (lightningcounter & 1) != 0 ? 17 : 0;
            cloudx = (cloudx - Math.Floor(Math.Cos(skyturn) * 4) * ticks / 4096.0) % 4;
            cloudy = (cloudy + Math.Floor(Math.Sin(skyturn) * 8) * ticks / 4096.0) % 4;
            double sn = Math.Sin(skypitch), cs = Math.Cos(skypitch);
            const double originalTilt = 6.0 / 7;
            const double cloudK = 1800.0 / 7;
            double halfScale = cloudK / projection.M11 / 600;
            double center = sn + originalTilt * cs;
            double slope = cs - originalTilt * sn;
            double rise = Math.Max(0.0, sn);
            double width = 1 + 0.55 * rise * (2 - rise);
            double height = 1 + 2.3 * rise;
            double perspectiveSlope = (1 - rise) / originalTilt;
            double horizontalScale = halfScale / (originalTilt * width);
            double verticalScale = 2 * cloudK / (140 * originalTilt * originalTilt * height);
            double centerRow = 0, gradientScale = 0, centerV = cloudy;
            if(rise > 0)
            {
                centerRow = (cloudK * cs / center - 160) / 140;
                gradientScale = cloudK / (140 * center * center);
                centerV += (1 + cs) * centerRow;
            }
            double u = cloudx - skyturn / Math.PI + 0.5;
            int tint = (sky.BaseColor & 0xffffff) | (96 << 24);
            // The original plane ends at the world horizon. Below it is black.
            DrawSkyQuad(General.Map.Data.WhiteTexture, 0, windowsize.Height, 0, 1, 0, 1, unchecked((int)0xff000000));
            var background = new List<FlatVertex>();
            var clouds = new List<FlatVertex>();
            for(int y = 0; y <= windowsize.Height; y++)
            {
                double q = (1.0 - 2.0 * y / windowsize.Height) / projection.M22;
                double h = sn + q * cs;
                if(h < 0) break;
                double row, half, v;
                if(rise > 0)
                {
                    // Share perspective between the texture and background gradient.
                    double denom = 1 + q * perspectiveSlope;
                    if(denom <= 0) continue;
                    double perspective = 1 / denom;
                    half = horizontalScale * perspective;
                    row = centerRow - q * gradientScale * perspective;
                    v = centerV - q * verticalScale * perspective;
                }
                else
                {
                    double denom = center + q * slope;
                    if(denom <= 0) continue;
                    row = (cloudK * (cs - q * sn) / denom - 160) / 140;
                    half = halfScale / denom;
                    v = cloudy + 2 * row;
                }
                int color = CloudGradient(sky.HighColor, sky.LowColor, Math.Max(0, Math.Min(1, row)), flash);
                background.Add(new FlatVertex { x = 0, y = y, c = color });
                background.Add(new FlatVertex { x = windowsize.Width, y = y, c = color });
                clouds.Add(new FlatVertex { x = 0, y = y, c = tint, u = (float)(u - half), v = (float)v });
                clouds.Add(new FlatVertex { x = windowsize.Width, y = y, c = tint, u = (float)(u + half), v = (float)v });
            }
            DrawCloudStrip(General.Map.Data.WhiteTexture, background);
            DrawCloudStrip(image, clouds);
        }

        private static int CloudGradient(int high, int low, double f, int flash)
        {
            int result = unchecked((int)0xff000000);
            for(int shift = 0; shift <= 16; shift += 8)
            {
                int a = Math.Min(255, (((high >> shift) & 255) * 2 & 255) + flash * 2);
                int b = Math.Min(255, (((low >> shift) & 255) * 2 & 255) + flash * 2);
                result |= (int)(a + (b - a) * f) << shift;
            }
            return result;
        }

        private void DrawCloudStrip(ImageData image, List<FlatVertex> vertices)
        {
            if(vertices.Count < 4) return;
            if(image.Texture == null || image.Texture.Disposed) image.CreateTexture();
            if(image.Texture == null || image.Texture.Disposed) return;
            graphics.Device.SetTexture(0, image.Texture);
            graphics.Shaders.Display2D.Texture1 = image.Texture;
            graphics.Shaders.Display2D.Begin();
            graphics.Shaders.Display2D.SetSettings(1f / image.Width, 1f / image.Height, 0f, 1f, true);
            graphics.Shaders.Display2D.BeginPass(1);
            graphics.Device.DrawUserPrimitives<FlatVertex>(PrimitiveType.TriangleStrip, 0, vertices.Count - 2, vertices.ToArray());
            graphics.Shaders.Display2D.EndPass();
            graphics.Shaders.Display2D.End();
        }

        private void DrawSkyPicture(string name, int bottom, float scale, float horizon, float shift, bool repeat, bool repeatBoth = false)
        {
            if(string.IsNullOrEmpty(name)) return;
            ImageData image = GetSkyPicture(name);
            if(image == null) return;
            if(!image.IsImageLoaded) image.LoadImage();
            if(image.LoadFailed || image.Width <= 0 || image.Height <= 0) return;
            float height = image.Height * scale;
            float y = horizon + (bottom - 120 + shift) * scale - height;
            float u = (160f - windowsize.Width / (2f * scale) - skyturn * 1024f / (2f * (float)Math.PI)) / image.Width;
            float u2 = u + windowsize.Width / (scale * image.Width);
            bool repeating = repeat && (shift > 0 || (repeatBoth && shift != 0));
            if(repeating) while(y > 0) y -= height;
            float limit = repeating && repeatBoth ? windowsize.Height : horizon + (bottom - 120 + shift) * scale;
            do
            {
                float top = Math.Max(0, y), end = Math.Min(windowsize.Height, y + height);
                if(end > top) DrawSkyQuad(image, top, end, u, u2, (top-y)/height, (end-y)/height, -1);
                y += height;
            } while(repeating && y < limit - 0.01f && y < windowsize.Height);
        }

        private void DrawSkyQuad(ImageData image, float top, float bottom, float u1, float u2, float v1, float v2, int color)
        {
            if(image.Texture == null || image.Texture.Disposed) image.CreateTexture();
            if(image.Texture == null || image.Texture.Disposed) return;
            FlatVertex[] verts = new FlatVertex[4];
            verts[0] = new FlatVertex { x = 0, y = top, c = color, u = u1, v = v1 };
            verts[1] = new FlatVertex { x = windowsize.Width, y = top, c = color, u = u2, v = v1 };
            verts[2] = new FlatVertex { x = 0, y = bottom, c = color, u = u1, v = v2 };
            verts[3] = new FlatVertex { x = windowsize.Width, y = bottom, c = color, u = u2, v = v2 };
            graphics.Device.SetTexture(0, image.Texture);
            graphics.Shaders.Display2D.Texture1 = image.Texture;
            graphics.Shaders.Display2D.Begin();
            graphics.Shaders.Display2D.SetSettings(1f / image.Width, 1f / image.Height, 0f, 1f, true);
            graphics.Shaders.Display2D.BeginPass(1);
            // Picture tiles repeat horizontally, but must not sample the opposite vertical edge.
            graphics.Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
            graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);
            graphics.Device.DrawUserPrimitives<FlatVertex>(PrimitiveType.TriangleStrip, 0, 2, verts);
            graphics.Shaders.Display2D.EndPass();
            graphics.Shaders.Display2D.End();
            graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
        }

		// This begins rendering world geometry
		public void StartGeometry()
		{
			// Advance the Doom 64 glowing sector lights (runs at the game's 30 tics per second)
			SectorGlow.Update();

			// Advance the Doom 64 texture scrolling (also runs at the game's 30 tics per second)
			TextureScroll.Update();

			// Advance the Doom 64 texture animations (ANIMDEFS, also 30 tics per second)
			if(General.Map.Data.Animations != null) General.Map.Data.Animations.Update();

			// Make collections (once, they are reused for every frame)
			if(geometry == null)
			{
				geometry = new Dictionary<ImageData, BinaryHeap<VisualGeometry>>[RENDER_PASSES];
				things = new Dictionary<ImageData, List<VisualThing>>[RENDER_PASSES];
				thingsbydistance = new BinaryHeap<VisualThing>();
				for(int i = 0; i < RENDER_PASSES; i++)
				{
					geometry[i] = new Dictionary<ImageData, BinaryHeap<VisualGeometry>>();
					things[i] = new Dictionary<ImageData, List<VisualThing>>();
				}
			}
			
			// Make sure nothing is left over from a previous frame that was not finished
			RecycleGeometry();
		}

		// This empties the collected geometry and things and keeps the collections for reuse
		private void RecycleGeometry()
		{
			if(geometry == null) return;
			
			for(int i = 0; i < RENDER_PASSES; i++)
			{
				foreach(BinaryHeap<VisualGeometry> heap in geometry[i].Values)
				{
					heap.Clear();
					geometryheappool.Push(heap);
				}
				geometry[i].Clear();

				foreach(List<VisualThing> list in things[i].Values)
				{
					list.Clear();
					thinglistpool.Push(list);
				}
				things[i].Clear();
			}
			thingsbydistance.Clear();
			wirelines.Clear();
			editlines.Clear();
		}

		// Match the original 8..3808 projection independently of editor view distance.
        private void SetupWorldFog(bool enabled, bool additive)
        {
            Vector4 parameters = new Vector4(0f, 0f, 0f, 0f);
            int color = unchecked((int)0xff000000);
            if(enabled && useworldfog && General.Map.FormatInterface.InDoom64Mode && !Renderer.FullBrightness)
            {
                SkyDefs.Definition sky = General.Map.GetVisualSky();
                int near = Math.Max(0, Math.Min(999, sky == null ? 985 : sky.FogFactor));
                float range = 1000f - near;
                const float farDepth = 1000f * 3808f / 3800f;
                const float depthScale = 8f * farDepth;
                parameters = new Vector4((farDepth - near) / range, depthScale / range, 1f, 0f);
                if(sky != null && !additive) color = sky.FogColor;
            }
            graphics.Shaders.World3D.SetDoom64Fog(parameters, color);
        }

        // This ends rendering world geometry
		public void FinishGeometry()
		{
			// Initial renderstates
			graphics.Device.SetRenderState(RenderState.CullMode, Cull.Counterclockwise);
			graphics.Device.SetRenderState(RenderState.ZEnable, true);
			graphics.Device.SetRenderState(RenderState.ZWriteEnable, true);
			graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, false);
			graphics.Device.SetRenderState(RenderState.AlphaTestEnable, false);
			graphics.Device.SetRenderState(RenderState.TextureFactor, -1);
			SetupWorldFog(true, false);
			graphics.Shaders.World3D.Begin();

			// SOLID PASS
			world = Matrix.Identity;
			ApplyMatrices3D();
			RenderSinglePass((int)RenderPass.Solid);

			// MASK PASS
			world = Matrix.Identity;
			ApplyMatrices3D();
			graphics.Device.SetRenderState(RenderState.AlphaTestEnable, true);
			RenderSinglePass((int)RenderPass.Mask);

			// ALPHA PASS
			world = Matrix.Identity;
			ApplyMatrices3D();
			graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, true);
			graphics.Device.SetRenderState(RenderState.AlphaTestEnable, false);
			graphics.Device.SetRenderState(RenderState.ZWriteEnable, false);
			graphics.Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
			graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
			RenderSinglePass((int)RenderPass.Alpha);

			// THINGS
            SetupWorldFog(false, false);
			if(!CleanView && renderthingcages) RenderThingCages();
            if(!CleanView) RenderThingArrows();    // villsa
			
			// WIREFRAME OF PICK-ONLY GEOMETRY
			if(!CleanView) RenderWireframe(wirelines, false);

			// ADDITIVE PASS
            SetupWorldFog(true, true);
			world = Matrix.Identity;
			ApplyMatrices3D();
			graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.One);
			RenderSinglePass((int)RenderPass.Additive);

			// Draw editing handles last, without fog, but respect nearer opaque geometry.
			SetupWorldFog(false, false);
			if(!CleanView && editlines.Count > 0) RenderWireframe(BuildEditRibbons(), true);
			
			// Remove references
			graphics.Shaders.World3D.Texture1 = null;
			
			// Done
			graphics.Shaders.World3D.End();
			
			// Release the references to the geometry, the collections are reused for the next frame
			RecycleGeometry();
		}

		// Make constant-width screen-space ribbons from world-space edit edges.
		// Clip at the near plane before projecting, so handles crossing the camera
		// stay well behaved. A small camera-ward shift avoids coplanar z fighting.
		private List<WorldVertex> BuildEditRibbons()
		{
			List<WorldVertex> result = new List<WorldVertex>(editlines.Count * 3);
			Size size = graphics.RenderTarget.ClientSize;
			float sx = projection.M11 * size.Width * 0.5f;
			float sy = projection.M22 * size.Height * 0.5f;
			if(sx <= 0f || sy <= 0f) return result;
			Vector3D right = new Vector3D(view3d.M11, view3d.M21, view3d.M31);
			Vector3D up = new Vector3D(view3d.M12, view3d.M22, view3d.M32);
			Vector3D forward = new Vector3D(-view3d.M13, -view3d.M23, -view3d.M33);
			const float near = PROJ_NEAR_PLANE * 1.01f;
			const float halfwidth = 2f; // four screen pixels, independent of distance
			for(int i = 0; i + 1 < editlines.Count; i += 2)
			{
				WorldVertex va = editlines[i], vb = editlines[i + 1];
				Vector3D a = new Vector3D(va.x, va.y, va.z) - cameraposition;
				Vector3D b = new Vector3D(vb.x, vb.y, vb.z) - cameraposition;
				float da = Vector3D.DotProduct(a, forward), db = Vector3D.DotProduct(b, forward);
				if(da < near && db < near) continue;
				if(da < near) { a += (b - a) * ((near - da) / (db - da)); da = near; }
				if(db < near) { b += (a - b) * ((near - db) / (da - db)); db = near; }
				float dx = sx * (Vector3D.DotProduct(b, right) / db - Vector3D.DotProduct(a, right) / da);
				float dy = sy * (Vector3D.DotProduct(b, up) / db - Vector3D.DotProduct(a, up) / da);
				float length = (float)Math.Sqrt(dx * dx + dy * dy);
				if(length < 0.001f) continue;
				Vector3D offset = right * (-dy * halfwidth / (length * sx)) + up * (dx * halfwidth / (length * sy));
				// Scale along each endpoint's view ray rather than moving the edge sideways.
				const float pull = 0.998f;
				Vector3D ap = cameraposition + (a + offset * da) * pull;
				Vector3D am = cameraposition + (a - offset * da) * pull;
				Vector3D bp = cameraposition + (b + offset * db) * pull;
				Vector3D bm = cameraposition + (b - offset * db) * pull;
				WorldVertex p0 = new WorldVertex(ap.x, ap.y, ap.z, va.c);
				WorldVertex p1 = new WorldVertex(am.x, am.y, am.z, va.c);
				WorldVertex p2 = new WorldVertex(bp.x, bp.y, bp.z, vb.c);
				WorldVertex p3 = new WorldVertex(bm.x, bm.y, bm.z, vb.c);
				result.Add(p0); result.Add(p1); result.Add(p2);
				result.Add(p2); result.Add(p1); result.Add(p3);
			}
			return result;
		}

		// Pick-only wireframes remain one-pixel lines. Edit handles use opaque ribbons.
		private void RenderWireframe(List<WorldVertex> vertices, bool handles)
		{
			int stride = handles ? 3 : 2;
			int vertexcount = vertices.Count - (vertices.Count % stride);
			if(vertexcount < stride) return;

			// Make sure the vertex buffer is large enough
			if((wirebuffer == null) || (wirebuffercapacity < vertexcount))
			{
				if(wirebuffer != null) wirebuffer.Dispose();
				wirebuffercapacity = Math.Max(vertexcount, 1024);
				wirebuffer = new VertexBuffer(General.Map.Graphics.Device, WorldVertex.Stride * wirebuffercapacity,
											  Usage.WriteOnly | Usage.Dynamic, VertexFormat.None, Pool.Default);
			}

			// Fill the buffer
			WorldVertex[] verts = (vertices.Count == vertexcount) ? vertices.ToArray() : vertices.GetRange(0, vertexcount).ToArray();
			DataStream bufferstream = wirebuffer.Lock(0, WorldVertex.Stride * vertexcount, LockFlags.Discard);
			bufferstream.WriteRange<WorldVertex>(verts);
			wirebuffer.Unlock();
			bufferstream.Dispose();

			// Set renderstates: see-through lines (alpha is in the vertex color) that are hidden by walls in front of them
			world = Matrix.Identity;
			ApplyMatrices3D();
			graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, true);
			graphics.Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
			graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
			graphics.Device.SetRenderState(RenderState.AlphaTestEnable, false);
			graphics.Device.SetRenderState(RenderState.ZEnable, true);
			graphics.Device.SetRenderState(RenderState.ZWriteEnable, false);
			graphics.Device.SetRenderState(RenderState.DepthBias, handles ? -0.000002f : WIREFRAME_DEPTH_BIAS);
			graphics.Device.SetRenderState(RenderState.SlopeScaleDepthBias, handles ? 0.0f : -1.0f);
			if(handles) graphics.Device.SetRenderState(RenderState.CullMode, Cull.None);
			graphics.Device.SetStreamSource(0, wirebuffer, 0, WorldVertex.Stride);
			graphics.Device.SetTexture(0, General.Map.Data.WhiteTexture.Texture);
			graphics.Shaders.World3D.Texture1 = General.Map.Data.WhiteTexture.Texture;
			graphics.Shaders.World3D.SetModulateColor(-1);
			graphics.Shaders.World3D.SetHighlightColor(0);
			graphics.Shaders.World3D.SetUVOffset(0.0f, 0.0f);
			graphics.Shaders.World3D.SetGlowLevel(0.0f);

			// Use vertex colors for the handles even in full-bright mode.
			graphics.Shaders.World3D.BeginPass(handles ? 0 : shaderpass);
			graphics.Shaders.World3D.ApplySettings();
			graphics.Device.DrawPrimitives(handles ? PrimitiveType.TriangleList : PrimitiveType.LineList, 0, vertexcount / stride);
			if(handles) graphics.Device.SetRenderState(RenderState.CullMode, Cull.Counterclockwise);
			graphics.Shaders.World3D.EndPass();

			// Restore the renderstates of the passes that follow
			graphics.Device.SetRenderState(RenderState.DepthBias, 0.0f);
			graphics.Device.SetRenderState(RenderState.SlopeScaleDepthBias, 0.0f);
			graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, true);
			graphics.Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
			graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
		}

        // villsa 9/15/11
        private void RenderThingArrows()
        {
            int currentshaderpass = shaderpass;
            int highshaderpass = shaderpass + 2;

            // Set renderstates
            graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, true);
            graphics.Device.SetRenderState(RenderState.AlphaTestEnable, false);
            graphics.Device.SetRenderState(RenderState.ZWriteEnable, false);
            graphics.Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
            graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
            graphics.Device.SetStreamSource(0, thingarrow, 0, WorldVertex.Stride);
            graphics.Device.SetTexture(0, General.Map.Data.WhiteTexture.Texture);
            graphics.Shaders.World3D.Texture1 = General.Map.Data.WhiteTexture.Texture;

            graphics.Shaders.World3D.BeginPass(shaderpass);
            foreach (VisualThing t in thingsbydistance)
            {
                // Things that have no direction don't get an arrow
                if (t.Thing.IconOffset != 0f) continue;

                // Determine the shader pass we want to use for this object
                int wantedshaderpass = (((t == highlighted) && showhighlight && !CleanView) || (t.Selected && showselection && !CleanView)) ? highshaderpass : shaderpass;

                // Switch shader pass?
                if (currentshaderpass != wantedshaderpass)
                {
                    graphics.Shaders.World3D.EndPass();
                    graphics.Shaders.World3D.BeginPass(wantedshaderpass);
                    currentshaderpass = wantedshaderpass;
                }

                // Setup matrix
                world = Matrix.Multiply(t.CageScales, t.Position);
                Matrix rot = Matrix.RotationYawPitchRoll(0.0f, 0.0f, t.Thing.Angle + Angle2D.PI);
                world = Matrix.Multiply(rot, world);
                ApplyMatrices3D();

                // Setup color
                if (currentshaderpass == highshaderpass)
                {
                    Color4 highcolor = CalculateHighlightColor((t == highlighted) && showhighlight && !CleanView, t.Selected && showselection && !CleanView);
                    graphics.Shaders.World3D.SetHighlightColor(highcolor.ToArgb());
                    highcolor.Alpha = 1.0f;
                    graphics.Shaders.World3D.SetModulateColor(highcolor.ToArgb());
                    graphics.Device.SetRenderState(RenderState.TextureFactor, highcolor.ToArgb());
                }
                else
                {
                    graphics.Shaders.World3D.SetModulateColor(t.CageColor);
                    graphics.Device.SetRenderState(RenderState.TextureFactor, t.CageColor);
                }

                // Render!
                graphics.Shaders.World3D.ApplySettings();
                graphics.Device.DrawPrimitives(PrimitiveType.LineList, 0, 3);
            }

            // Done
            graphics.Shaders.World3D.EndPass();
            graphics.Shaders.World3D.SetModulateColor(-1);
            graphics.Device.SetRenderState(RenderState.TextureFactor, -1);
        }

		// This renders all thing cages
		private void RenderThingCages()
		{
			int currentshaderpass = shaderpass;
			int highshaderpass = shaderpass + 2;

			// Set renderstates
			graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, true);
			graphics.Device.SetRenderState(RenderState.AlphaTestEnable, false);
			graphics.Device.SetRenderState(RenderState.ZWriteEnable, false);
			graphics.Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
			graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
			graphics.Device.SetStreamSource(0, thingcage, 0, WorldVertex.Stride);
			graphics.Device.SetTexture(0, General.Map.Data.WhiteTexture.Texture);
			graphics.Shaders.World3D.Texture1 = General.Map.Data.WhiteTexture.Texture;

			graphics.Shaders.World3D.BeginPass(shaderpass);
			foreach(VisualThing t in thingsbydistance)
			{
				// Determine the shader pass we want to use for this object
				int wantedshaderpass = (((t == highlighted) && showhighlight && !CleanView) || (t.Selected && showselection && !CleanView)) ? highshaderpass : shaderpass;

				// Switch shader pass?
				if(currentshaderpass != wantedshaderpass)
				{
					graphics.Shaders.World3D.EndPass();
					graphics.Shaders.World3D.BeginPass(wantedshaderpass);
					currentshaderpass = wantedshaderpass;
				}

				// Setup matrix
				world = Matrix.Multiply(t.CageScales, t.Position);
				ApplyMatrices3D();

				// Setup color
				if(currentshaderpass == highshaderpass)
				{
					Color4 highcolor = CalculateHighlightColor((t == highlighted) && showhighlight && !CleanView, t.Selected && showselection && !CleanView);
					graphics.Shaders.World3D.SetHighlightColor(highcolor.ToArgb());
					highcolor.Alpha = 1.0f;
					graphics.Shaders.World3D.SetModulateColor(highcolor.ToArgb());
					graphics.Device.SetRenderState(RenderState.TextureFactor, highcolor.ToArgb());
				}
				else
				{
					// Thing color at partial opacity, so the wireframe isn't too bright
					int cagecolor = (t.CageColor & 0x00FFFFFF) | (THING_CAGE_ALPHA << 24);
					graphics.Shaders.World3D.SetModulateColor(cagecolor);
					graphics.Device.SetRenderState(RenderState.TextureFactor, cagecolor);
				}

				// Render!
				graphics.Shaders.World3D.ApplySettings();
				graphics.Device.DrawPrimitives(PrimitiveType.LineList, 0, 12);
			}

			// Done
			graphics.Shaders.World3D.EndPass();
			graphics.Shaders.World3D.SetModulateColor(-1);
			graphics.Device.SetRenderState(RenderState.TextureFactor, -1);
		}

		// Returns the squared distance from the camera to the center of a
		// geometry's vertices. Squared distance is sufficient for sorting.
		private float GetGeometryDistanceSquared(VisualGeometry geometry)
		{
			WorldVertex[] vertices = geometry.Vertices;
			if(vertices == null || vertices.Length == 0) return 0.0f;

			float x = 0.0f;
			float y = 0.0f;
			float z = 0.0f;
			for(int i = 0; i < vertices.Length; i++)
			{
				x += vertices[i].x;
				y += vertices[i].y;
				z += vertices[i].z;
			}
			float invcount = 1.0f / vertices.Length;
			x = x * invcount - cameraposition.x;
			y = y * invcount - cameraposition.y;
			z = z * invcount - cameraposition.z;
			return x * x + y * y + z * z;
		}

		// A texture group can contain several transparent surfaces. Use its
		// average center distance to establish a back-to-front order between
		// texture groups, then sort individual surfaces within each group.
		private float GetAverageGeometryDistanceSquared(BinaryHeap<VisualGeometry> geometries)
		{
			if(geometries.Count == 0) return 0.0f;
			float total = 0.0f;
			foreach(VisualGeometry geometry in geometries)
				total += GetGeometryDistanceSquared(geometry);
			return total / geometries.Count;
		}

		// This performs a single render pass
		private void RenderSinglePass(int pass)
		{
			int currentshaderpass = shaderpass;
			int highshaderpass = shaderpass + 2;
			
			// Get geometry for this pass
			Dictionary<ImageData, BinaryHeap<VisualGeometry>> geopass = geometry[pass];
			
			// Texture mirroring is only used by Doom 64 maps. The sampler state is only changed when
			// it actually differs from what is currently set, instead of for every single draw call.
			bool doom64mode = General.Map.FormatInterface.InDoom64Mode;
			bool mirroru = false;
			bool mirrorv = false;
			Linedef lastflagsline = null;
			bool lastlinemirroru = false;
			bool lastlinemirrorv = false;
			if(doom64mode)
			{
				graphics.Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
				graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
			}
			
			// The effect settings only need to be committed when something changed since the last draw
			bool settingsdirty = true;
			int lasthighlightcolor = 0;
			bool havehighlightcolor = false;
			float lastglow = 0.0f;
			bool haveglow = false;
			float lastscrollu = 0.0f;
			float lastscrollv = 0.0f;
			float lastscrollz = 0.0f;
			float depthbias = 0.0f;
			float slopedepthbias = 0.0f;

			// Begin rendering with this shader
			graphics.Shaders.World3D.BeginPass(shaderpass);
			
			// Render the geometry collected. Transparent geometry must be drawn
			// back-to-front. Sorting only by sector (the normal BinaryHeap order)
			// is insufficient because alpha blending does not write to the Z buffer.
			List<KeyValuePair<ImageData, BinaryHeap<VisualGeometry>>> rendergroups =
				new List<KeyValuePair<ImageData, BinaryHeap<VisualGeometry>>>(geopass);
			if(pass == (int)RenderPass.Alpha)
			{
				rendergroups.Sort(delegate(KeyValuePair<ImageData, BinaryHeap<VisualGeometry>> a,
					KeyValuePair<ImageData, BinaryHeap<VisualGeometry>> b)
				{
					return GetAverageGeometryDistanceSquared(b.Value).CompareTo(GetAverageGeometryDistanceSquared(a.Value));
				});
			}

			foreach(KeyValuePair<ImageData, BinaryHeap<VisualGeometry>> group in rendergroups)
			{
				ImageData curtexture;

				// Doom 64 animated textures (ANIMDEFS) show the current frame instead
				ImageData grouptexture = group.Key;
				if(doom64mode && (grouptexture != null) && (General.Map.Data.Animations != null))
					grouptexture = General.Map.Data.Animations.Translate(grouptexture);

				// What texture to use?
				if(grouptexture is UnknownImage)
					curtexture = General.Map.Data.UnknownTexture3D;
				else if((grouptexture != null) && grouptexture.IsImageLoaded && !grouptexture.IsDisposed)
					curtexture = grouptexture;
				else
					curtexture = General.Map.Data.Hourglass3D;

				// Create Direct3D texture if still needed
				if((curtexture.Texture == null) || curtexture.Texture.Disposed)
					curtexture.CreateTexture();

				// Texture changed, so the effect settings must be committed again
				settingsdirty = true;
				
				// Apply texture
                if (showlightonly)  // villsa
                {
                    if (!graphics.Shaders.Enabled) graphics.Device.SetTexture(0, General.Map.Data.WhiteTexture.Texture);
                    graphics.Shaders.World3D.Texture1 = General.Map.Data.WhiteTexture.Texture;
                }
                else
                {
                    if (!graphics.Shaders.Enabled) graphics.Device.SetTexture(0, curtexture.Texture);
                    graphics.Shaders.World3D.Texture1 = curtexture.Texture;
                }
				
				// Go for all geometry that uses this texture. Within an alpha
				// texture group, draw the farthest geometry first as well.
				VisualSector sector = null;
				List<VisualGeometry> rendergeometry = new List<VisualGeometry>(group.Value);
				if(pass == (int)RenderPass.Alpha)
			{
				rendergeometry.Sort(delegate(VisualGeometry a, VisualGeometry b)
				{
					return GetGeometryDistanceSquared(b).CompareTo(GetGeometryDistanceSquared(a));
				});
			}
				foreach(VisualGeometry g in rendergeometry)
				{
					// Changing sector?
					if(!object.ReferenceEquals(g.Sector, sector))
					{
						// Update the sector if needed
						if(g.Sector.NeedsUpdateGeo) g.Sector.Update();

						// Only do this sector when a vertexbuffer is created
						if(g.Sector.GeometryBuffer != null)
						{
							// Change current sector
							sector = g.Sector;

							// Set stream source
							graphics.Device.SetStreamSource(0, sector.GeometryBuffer, 0, WorldVertex.Stride);
						}
						else
						{
							sector = null;
						}
					}	
					
					if(sector != null)
					{
						// Determine the shader pass we want to use for this object
						int wantedshaderpass = (((g == highlighted) && g.HighlightFace && showhighlight && !CleanView) || (g.Selected && showselection && !CleanView)) ? highshaderpass : shaderpass;
						
						// Switch shader pass?
						if(currentshaderpass != wantedshaderpass)
						{
							graphics.Shaders.World3D.EndPass();
							graphics.Shaders.World3D.BeginPass(wantedshaderpass);
							currentshaderpass = wantedshaderpass;
							settingsdirty = true;
						}

                        // villsa - mirror UVs if special flags are set
                        if (doom64mode)
                        {
                            // Find out what is wanted for this line (the flags are only looked up when the line changes)
                            Linedef gline = g.TextureFlagsLine;
                            if (!object.ReferenceEquals(gline, lastflagsline))
                            {
                                lastflagsline = gline;
                                lastlinemirroru = (gline != null) && gline.IsFlagSet("1073741824");
                                lastlinemirrorv = (gline != null) && gline.IsFlagSet("2147483648");
                            }

                            // Only change the sampler state when it differs from the current state
                            if (lastlinemirroru != mirroru)
                            {
                                mirroru = lastlinemirroru;
                                graphics.Device.SetSamplerState(0, SamplerState.AddressU, mirroru ? TextureAddress.Mirror : TextureAddress.Wrap);
                            }
                            if (lastlinemirrorv != mirrorv)
                            {
                                mirrorv = lastlinemirrorv;
                                graphics.Device.SetSamplerState(0, SamplerState.AddressV, mirrorv ? TextureAddress.Mirror : TextureAddress.Wrap);
                            }
                        }
						
						// Set the colors to use
						if(!graphics.Shaders.Enabled)
						{
							graphics.Device.SetTexture(2, (g.Selected && showselection && !CleanView) ? selectionimage.Texture : null);
							graphics.Device.SetTexture(3, ((g == highlighted) && g.HighlightFace && showhighlight && !CleanView) ? highlightimage.Texture : null);
						}
						else
						{
							// Only update the highlight color when it differs from the previous draw
							int highlightargb = CalculateHighlightColor((g == highlighted) && g.HighlightFace && showhighlight && !CleanView, (g.Selected && showselection && !CleanView)).ToArgb();
							if(!havehighlightcolor || (highlightargb != lasthighlightcolor))
							{
								graphics.Shaders.World3D.SetHighlightColor(highlightargb);
								lasthighlightcolor = highlightargb;
								havehighlightcolor = true;
								settingsdirty = true;
							}
							
							// Doom 64 glowing sector specials add light to the texture, only update when it differs
							float glow = SectorGlow.GetGlow(g.GlowSector);
							if(!haveglow || (glow != lastglow))
							{
								graphics.Shaders.World3D.SetGlowLevel(glow);
								lastglow = glow;
								haveglow = true;
								settingsdirty = true;
							}
							
							// Doom 64 scrolling textures, only update when the offset differs from the previous draw
							float scrollu, scrollv, scrollz;
							TextureScroll.GetOffset(g, out scrollu, out scrollv, out scrollz);
							if((scrollu != lastscrollu) || (scrollv != lastscrollv) || (scrollz != lastscrollz))
							{
								graphics.Shaders.World3D.SetUVOffset(scrollu, scrollv, scrollz);
								lastscrollu = scrollu;
								lastscrollv = scrollv;
								lastscrollz = scrollz;
								settingsdirty = true;
							}
							
							// Commit the effect settings, but only when something changed
							if(settingsdirty)
							{
								graphics.Shaders.World3D.ApplySettings();
								settingsdirty = false;
							}
						}
						
						// Coplanar ENHANCED preview materials take precedence over
						// the physical wall/flat without moving its map coordinates.
						if(depthbias != g.RenderDepthBias)
						{
							depthbias = g.RenderDepthBias;
							graphics.Device.SetRenderState(RenderState.DepthBias, depthbias);
						}
						if(slopedepthbias != g.RenderSlopeScaleDepthBias)
						{
							slopedepthbias = g.RenderSlopeScaleDepthBias;
							graphics.Device.SetRenderState(RenderState.SlopeScaleDepthBias, slopedepthbias);
						}
						graphics.Device.DrawPrimitives(PrimitiveType.TriangleList, g.VertexOffset, g.Triangles);
					}
				}
			}
			
			if(depthbias != 0.0f) graphics.Device.SetRenderState(RenderState.DepthBias, 0.0f);
			if(slopedepthbias != 0.0f) graphics.Device.SetRenderState(RenderState.SlopeScaleDepthBias, 0.0f);

			// villsa - reset samplers to default wrappings
			if(doom64mode && (mirroru || mirrorv))
			{
				graphics.Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
				graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
			}

			// Things are never scrolled, so make sure nothing is left over from the geometry
			if((lastscrollu != 0.0f) || (lastscrollv != 0.0f) || (lastscrollz != 0.0f)) graphics.Shaders.World3D.SetUVOffset(0.0f, 0.0f);

			// Things set their own glow below, so make sure nothing is left over from the geometry
			if(haveglow && (lastglow != 0.0f)) graphics.Shaders.World3D.SetGlowLevel(0.0f);

			// Get things for this pass
			Dictionary<ImageData, List<VisualThing>> thingspass = things[pass];
			if(thingspass.Count > 0)
			{
				// Texture addressing
				graphics.Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Clamp);
				graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);
				graphics.Device.SetSamplerState(0, SamplerState.AddressW, TextureAddress.Clamp);

				// Render things collected
				foreach(KeyValuePair<ImageData, List<VisualThing>> group in thingspass)
				{
					ImageData curtexture;

					if(!(group.Key is UnknownImage))
					{
						// What texture to use?
						if((group.Key != null) && group.Key.IsImageLoaded && !group.Key.IsDisposed)
							curtexture = group.Key;
						else
							curtexture = General.Map.Data.Hourglass3D;

						// Create Direct3D texture if still needed
						if((curtexture.Texture == null) || curtexture.Texture.Disposed)
							curtexture.CreateTexture();

						// Apply texture
						if(!graphics.Shaders.Enabled) graphics.Device.SetTexture(0, curtexture.Texture);
						graphics.Shaders.World3D.Texture1 = curtexture.Texture;

						// Render all things with this texture
						foreach(VisualThing t in group.Value)
						{
							// Update buffer if needed
							t.Update();

							// Only do this sector when a vertexbuffer is created
							if(t.GeometryBuffer != null)
							{
								// Determine the shader pass we want to use for this object
								int wantedshaderpass = (((t == highlighted) && showhighlight && !CleanView) || (t.Selected && showselection && !CleanView)) ? highshaderpass : shaderpass;

								// Switch shader pass?
								if(currentshaderpass != wantedshaderpass)
								{
									graphics.Shaders.World3D.EndPass();
									graphics.Shaders.World3D.BeginPass(wantedshaderpass);
									currentshaderpass = wantedshaderpass;
								}

								// Set the colors to use
								if(!graphics.Shaders.Enabled)
								{
									graphics.Device.SetTexture(2, (t.Selected && showselection && !CleanView) ? selectionimage.Texture : null);
									graphics.Device.SetTexture(3, ((t == highlighted) && showhighlight && !CleanView) ? highlightimage.Texture : null);
								}
								else
								{
									graphics.Shaders.World3D.SetHighlightColor(CalculateHighlightColor((t == highlighted) && showhighlight && !CleanView, (t.Selected && showselection && !CleanView)).ToArgb());

									// Things standing in a glowing sector glow with it (camera and trigger icons are fullbright)
									Thing thing = t.Thing;
									bool thingglows = (thing != null) && (thing.Type != 0) && (thing.Type != 89);
									graphics.Shaders.World3D.SetGlowLevel(thingglows ? SectorGlow.GetGlow(thing.Sector) : 0.0f);
								}

								// Create the matrix for positioning / rotation
								world = t.Orientation;
								if(t.Billboard) world = Matrix.Multiply(world, billboard);
								world = Matrix.Multiply(world, t.Position);
								ApplyMatrices3D();
								graphics.Shaders.World3D.ApplySettings();

								// Apply buffer
								graphics.Device.SetStreamSource(0, t.GeometryBuffer, 0, WorldVertex.Stride);

								// Render!
								graphics.Device.DrawPrimitives(PrimitiveType.TriangleList, 0, t.Triangles);
							}
						}
					}
				}
				
				// Texture addressing
				graphics.Device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Wrap);
				graphics.Device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Wrap);
				graphics.Device.SetSamplerState(0, SamplerState.AddressW, TextureAddress.Wrap);
			}

			// Don't let the glow or scrolling leak into whatever is rendered next
			graphics.Shaders.World3D.SetGlowLevel(0.0f);
			graphics.Shaders.World3D.SetUVOffset(0.0f, 0.0f);

			// Done rendering with this shader
			graphics.Shaders.World3D.EndPass();
		}

		// This calculates the highlight/selection color
		public Color4 CalculateHighlightColor(bool ishighlighted, bool isselected)
		{
			Color4 highlightcolor = isselected ? General.Colors.Selection.ToColorValue() : General.Colors.Highlight.ToColorValue();
			highlightcolor.Alpha = ishighlighted ? highlightglowinv : highlightglow;
			return highlightcolor;
		}
		
		// This finishes rendering
		public void Finish()
		{
            General.Plugins.OnPresentDisplayBegin();

            // Done
            graphics.FinishRendering();
			graphics.Present();
			highlighted = null;
		}
		
		#endregion
		
		#region ================== Rendering
		
		// This sets the highlighted object for the rendering
		public void SetHighlightedObject(IVisualPickable obj)
		{
			highlighted = obj;
		}
		
		// This collects a visual sector's geometry for rendering
		public void AddSectorGeometry(VisualGeometry g)
        {
            if(!CleanView && g.Triangles > 0)
                g.AppendEditWireframe(editlines, g == highlighted && showhighlight, showselection);
			// Pick-only geometry (invisible, but targetable) is only drawn to show the highlight or selection
			bool pickonlyvisible = false;
			if(g.PickOnly)
			{
				// It always gets a thin wireframe, so it can be seen
				if(!CleanView && g.Triangles > 0) g.AppendWireframe(wirelines);

				if(!((g == highlighted) && g.HighlightFace && showhighlight && !CleanView) && !(g.Selected && showselection && !CleanView))
					return;
				
				// It is drawn as a see-through white sheet, so only the translucent glow shows
				pickonlyvisible = true;
			}
			
			// Must have a texture and vertices
			if((g.Texture != null) && (g.Triangles > 0))
			{
				Dictionary<ImageData, BinaryHeap<VisualGeometry>> geopass = geometry[pickonlyvisible ? (int)RenderPass.Alpha : g.RenderPassInt];
				BinaryHeap<VisualGeometry> group;
				ImageData grouptexture = pickonlyvisible ? General.Map.Data.WhiteTexture : g.Texture;
				
				// Texture group not yet collected?
				if(!geopass.TryGetValue(grouptexture, out group))
				{
					// Create texture group (reuse an old one when possible)
					group = (geometryheappool.Count > 0) ? geometryheappool.Pop() : new BinaryHeap<VisualGeometry>();
					geopass.Add(grouptexture, group);
				}
				
				// Add geometry to texture group
				group.Add(g);
			}
		}

		// This collects a visual sector's geometry for rendering
		public void AddThingGeometry(VisualThing t)
		{
			// Select the sprite rotation that faces the camera
			t.UpdateSpriteFrame();
            if(CleanView && (!(t.Texture is SpriteImage) || t.Texture.LoadFailed || t.Thing.Type == 0 || t.Thing.Type == 89 || t.Thing.IsFlagSet("32"))) return;

			// Make sure the distance to camera is calculated
			t.CalculateCameraDistance(cameraposition);
			thingsbydistance.Add(t);
			
			// Must have a texture!
			if(t.Texture != null)
			{
				Dictionary<ImageData, List<VisualThing>> thingspass = things[t.RenderPassInt];
				List<VisualThing> group;
				
				// Texture group not yet collected?
				if(!thingspass.TryGetValue(t.Texture, out group))
				{
					// Create texture group (reuse an old one when possible)
					group = (thinglistpool.Count > 0) ? thinglistpool.Pop() : new List<VisualThing>();
					thingspass.Add(t.Texture, group);
				}

				// Add geometry to texture group
				group.Add(t);
			}
		}

		// This renders the crosshair
		public void RenderCrosshair()
		{
			// Set renderstates
			graphics.Device.SetRenderState(RenderState.CullMode, Cull.None);
			graphics.Device.SetRenderState(RenderState.ZEnable, false);
			graphics.Device.SetRenderState(RenderState.AlphaBlendEnable, true);
			graphics.Device.SetRenderState(RenderState.AlphaTestEnable, false);
			graphics.Device.SetRenderState(RenderState.SourceBlend, Blend.SourceAlpha);
			graphics.Device.SetRenderState(RenderState.DestinationBlend, Blend.InverseSourceAlpha);
			graphics.Device.SetRenderState(RenderState.TextureFactor, -1);
			graphics.Device.SetTransform(TransformState.World, Matrix.Identity);
			graphics.Device.SetTransform(TransformState.Projection, Matrix.Identity);
			ApplyMatrices2D();
			
			// Texture
			if(crosshairbusy)
			{
				if(General.Map.Data.CrosshairBusy3D.Texture == null) General.Map.Data.CrosshairBusy3D.CreateTexture();
				graphics.Device.SetTexture(0, General.Map.Data.CrosshairBusy3D.Texture);
				graphics.Shaders.Display2D.Texture1 = General.Map.Data.CrosshairBusy3D.Texture;
			}
			else
			{
				if(General.Map.Data.Crosshair3D.Texture == null) General.Map.Data.Crosshair3D.CreateTexture();
				graphics.Device.SetTexture(0, General.Map.Data.Crosshair3D.Texture);
				graphics.Shaders.Display2D.Texture1 = General.Map.Data.Crosshair3D.Texture;
			}
			
			// Draw
			graphics.Shaders.Display2D.Begin();
			graphics.Shaders.Display2D.SetSettings(1.0f, 1.0f, 0.0f, 1.0f, true);
			graphics.Shaders.Display2D.BeginPass(1);
			graphics.Device.DrawUserPrimitives<FlatVertex>(PrimitiveType.TriangleStrip, 0, 2, crosshairverts);
			graphics.Shaders.Display2D.EndPass();
			graphics.Shaders.Display2D.End();
		}

		// This switches fog on and off
		public void SetFogMode(bool usefog)
		{
			usefog = usefog && ShowSkyAndFog;
            useworldfog = usefog;
            // Avoid applying legacy view-distance fog on top of Doom 64 shader fog.
            graphics.Device.SetRenderState(RenderState.FogEnable, usefog &&
                (!General.Map.FormatInterface.InDoom64Mode || !graphics.Shaders.Enabled));
		}

		// This siwtches crosshair busy icon on and off
		public void SetCrosshairBusy(bool busy)
		{
			crosshairbusy = busy;
		}
		
		#endregion
	}
}
