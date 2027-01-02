# Changelog

## Unreleased

- ANR upscaling and ANR frame generation are now separate: pick "ANR" in the Upscaler addon list for upscaling only
- Apex Neural Rendering 0.2: upscaling (DirectX 12) and frame generation from the new all-in-one add-on; press Download once to get it
- ReShade is handled only by ReShade Manager: the ReShade switch, menu item and "ReShade by default" setting are gone

## 1.0.1

- Old DittoSR files are removed from games on inject and when HelixSR is turned on
- DittoSR and HelixSR now show up and load on OptiScaler nightly

### New
- Fixed: games you removed OptiScaler from are no longer injected again after restarting Playnite
- DittoSR upscaler: download it under FSR DLLs, then pick it per game
- One simple frame generation list per game, with "Custom" for the detailed settings
- Nukem's FSR frame generation support
- DLSS model choice for HelixSR: Model E (default) or Preset K (sharper)
- HelixSR Vulkan kernels, and copying an existing HelixSR Desktop build
- Inject all installed and newly added games automatically
- Option to save OptiScaler.log

### Changed
- ReShade Manager's ReShade build is always used
- Only installed providers are shown for Nukems, HelixSR and Apex in Nvngx replacement
- NVIDIA Reflex follows the game's own setting

### Fixed
- ReShade loading with OptiScaler
- Apex frame generation folder handling
- Build errors
