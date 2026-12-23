# LobbyWatch icon

[LobbyWatch.ico](LobbyWatch.ico) supplies the executable icon and the embedded WinForms resource. The sidebar and the first setup page use the 128 px map frame at any scale. The tray uses the system's small icon size. Map verdicts keep their own symbols and colors.

| Source artwork | Square frames in the ICO, in pixels |
| --- | --- |
| [Compact shield](LobbyWatch-small.png) | 16, 20, 24, 28, 32 |
| [Shield and map](LobbyWatch.png) | 36, 40, 44, 48, 52, 56, 60, 64, 72, 80, 96, 128, 256 |

Scale each frame directly from its transparent PNG using high-quality bicubic interpolation. Store the frames through 80 px as 32-bit Windows bitmaps with an AND mask for fully transparent pixels. Store the larger frames as PNGs.

## Artwork prompts

The built-in ImageGen tool adapted the supplied reference with this prompt.

> Adapt the supplied reference into one polished square Windows application icon for LobbyWatch. Preserve the distinctive dark navy medieval shield with a warm gold faceted rim, vivid emerald green eye and check mark in its pupil, over the open parchment map with curled edges, forest green land and a winding blue river. Enlarge the shield to dominate 78% of the width and reach almost the whole height, overlapping the map at top and bottom. Make the luminous eye fill the shield face. Keep the eye, check and pupil bold, clear and centered. Front view, symmetrical silhouette, crisp chunky dark outlines, clean vector-like cel shading, restrained highlights and rich saturated colors. Simplify tiny details for legibility, no clutter. Fill the canvas with a narrow safe margin on all sides. Fully transparent background outside the silhouette. No shadow outside, no tile or frame, no lettering, no mockup.

The second pass used the resulting map icon as its reference.

> Make a faithful tiny-size version of this exact Windows icon for the 16 px system tray. Keep only the central shield, eliminating the map and all its parts entirely. Keep the same navy shield, warm gold border, bright emerald eye, dark pupil and green check. Scale up the check and make it very thick. The single large eye fills the face from rim to rim. Reduce the rim to one continuous thick bright gold band with a slim dark outside keyline, removing all rivets, plates, subdivisions and internal decorations. Extremely clean, simple, bold flat vector shapes, high contrast. Front-view shield is as wide as it is tall and perfectly centered, nearly touching all four edges of the square canvas, with no clipping. Isolated on a truly transparent background. No text, shadow, glow, tile or extra elements.
