# Custodia artwork

The gold C wraps around a single asset. Use the SVG files as originals. The text is outlined so no font installation is required.

| Asset | Use |
| --- | --- |
| `custodia-mark` | Rounded avatar or favicon |
| `custodia-mark-square` | Full square for platforms that apply their own corner mask |
| `custodia-logo` | Mark and name together |
| `custodia-wordmark` | Name alone |
| `custodia-social-preview.png` | GitHub social preview at 1280 × 640 |

Use the `-dark` versions on dark backgrounds. Keep the mark on its navy tile (#13202C) to preserve contrast with the gold (#F4C430). For iOS, extend the navy to all four corners. For macOS, leave one twelfth of the canvas clear on each side.

## Where it is used
The apps and the web app cannot read this folder when they are built, so they hold copies. Tests fail if a copy of the logo differs from the original here.

- **App:** `app/assets/custodia-logo-dark.png`, on the sign-in page and in the sidebar.
- **Start screens:** `LaunchImage` for iOS and `launch_mark.png` for Android, both made from `custodia-mark-square.svg`.
- **Web:** `web/public/logo.svg`, a copy of `custodia-logo-dark.svg`, and `web/public/icon.svg`, a copy of `custodia-mark.svg`.
- **App icons** for all four platforms.
