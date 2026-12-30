# Doom Builder 64 Classic

Doom Builder 64 Classic is a continuation of the classic Doom Builder 64 by Samuel Villarreal (Kaiser), originally based on Pascal van der Heiden's (CodeImp) Doom Builder 2. It incorporates updates from Styd's Doom Builder 64 Enhanced, Kovic's Doom Builder 64, iori's Doom Builder 64, and boris' GZDoom Builder. Various AI agents have been used in feature planning, code cleanup, and debugging. Alongside Styd's Doom Builder 64 II, it provides a fully featured Doom 64 map editor while adding support for the Doom 64 Enhanced mapping format.

## Installation

Download the standalone build from the Releases page, extract the archive, and run `Builder.exe`. Supply your own Doom 64 WAD as a resource, and configure your preferred game executable and testing parameters under **Tools → Game Configurations**. On Windows, enable .NET Framework 3.5 if required.

The Windows build can also be used on Linux through Steam Proton. Add `Builder.exe` to Steam as a non-Steam game, then enable a Proton compatibility tool under the game's **Properties → Compatibility**. The editor includes compatibility improvements for texture browsing and Direct3D shader rendering under Wine. This is not a native Linux build, and setup may vary with the Proton version.

## Map Formats and Compilation

Two game configurations are available:

- **Doom 64:** The original map format, suitable for conventional Doom 64 mapping.
- **Doom 64 Enhanced:** An extended map format that supports advanced visual and collision effects through an additional `ENHANCED` lump.

BSP64 Enhanced, D64BSP, and ELFBSP are supplied as nodebuilders. The classic format can use any suitable Doom 64 nodebuilder. The Enhanced format requires a current version of BSP64 Enhanced; its default configuration compiles the additional features into native Doom 64 map data.

Nodebuilders for saving and testing maps can be configured under **Tools → Game Configurations**. Use the appropriate settings for your target engine and test maps in-game, particularly those approaching engine limits.

### Doom 64 Enhanced

The Enhanced format allows mappers to create and edit advanced effects directly in the editor:

- False flats for effects such as deep water, floating surfaces, and fake ceilings.
- Floating sectors and wall bands for layered architectural detail.
- Independent top and bottom clipping grid densities for sprite and surface sorting.
- Invisible collision geometry using **No BSP** linedefs, and hidden sector planes using **No Flats**.
- Additional controls for blockmap inclusion, sidedef merging, **Blind to Monsters**, and custom sector and linedef labels.

Surface creation and linking tools automatically establish donor and receptor relationships, which can be inspected and edited in 2D and Visual Mode.

BSP64 Enhanced compiles these features into native map data without requiring engine modifications, while preserving the editable Enhanced data for future revisions. Floating sectors are primarily visual effects and remain subject to the original engine's collision and rendering limitations.

## Visual Mode

Visual Mode provides a game-like preview of Doom 64 maps with improvements to:

- Colored lighting, wall gradients, texture alignment, and transparency.
- Animated and scrolling textures, liquid effects, and switch graphics.
- Skies and fog, including custom `SKYDEFS` definitions, scrolling clouds, fire skies, and lightning.
- Enhanced surfaces, including direct editing of their textures and heights.

**Show Sky and Fog** (X by default) toggles sky and fog rendering. **Clean View** (Z by default) hides editing overlays and editor-only things for a clearer in-game-style preview.

## Mapping and Analysis Tools

In addition to the classic mapping tools, the editor includes several Doom 64-specific utilities:

- **Visible Geometry Mode:** A heatmap of estimated visible geometry, useful for identifying potential Nintendo 64 performance bottlenecks.
- **Blockmap, REJECT, and Automap Modes:** Inspect collision coverage, sector visibility, and automap appearance.
- **Sound Propagation Mode:** Visualize how sound passes between sectors and through sound-blocking linedefs.
- **Echo Mode:** View and edit sector echo settings, with automatic echo assignment based on map geometry.
- **Map Analysis Mode:** Check for common mapping errors, including missing textures, invalid lines, and missing macro references.
- **Script Editor:** Edit and compile Doom 64 macros using the included BLAM compiler, and edit global lumps such as `MAPINFO`, `ANIMDEFS`, and `SKYDEFS`.

Multithreaded resource loading and visible geometry analysis help improve responsiveness on complex maps.

## Interface

Doom Builder 64 Classic supports high-DPI scaling, including scaled toolbars, icons, dialogs, and status displays. The interface offers light and dark themes, with a System default option that follows the Windows theme. Select your preferred theme under **Tools → Preferences → Appearance**.

## Compiling from Source

The editor is built using Microsoft Visual Studio 2026.

1. Install the .NET desktop development tools and the legacy .NET Framework 3.5 targeting components.
2. Open `Builder.sln` in Visual Studio and select the **Release | x86** solution configuration. The editor and plugins target .NET Framework 3.5.
3. If assembly references cannot be resolved, reference the bundled x86 `SlimDX.dll`, `Trackbar.dll`, and `Sharpzip.dll` in the `Build` directory.
4. Build the entire solution to compile the editor and its plugins.

The executable is written to `Build\Builder.exe`, and the plugins to `Build\Plugins`. Keep the included configuration files, compiler executables, libraries, and resources in their original directories when running or distributing the build.
