# Documentation design review

Compared the bundled Curio documentation with https://design.drusellers.com/ using its published agent guidance, current CSS token declarations, and the typography, surfaces, and navigation foundations. This is a product-specific review, not a parallel design-system specification.

## Applied

- Use the published **dtools** palette, including its separately lightened action/link colors, selected surface, muted text, borders, and error color. Bundle the CSS locally; no remote fonts, assets, scripts, or new runtime dependencies.
- Explicit `data-theme="dtools"` and dark native controls. The requested fixed theme takes precedence over the foundation's usual system-preference default; no theme picker or browser persistence added.
- Limit top-level prose to 72ch while preserving wider code, tables, diagrams, and playground layouts.
- Distinguish field boundaries from quiet surface separators; keep disabled controls legible and give errors a dedicated color alongside the existing text/weight indicators.
- Replace individual parser-statistic boxes with quiet row separators. Keep one primary action: Parse SQL; Explain remains secondary.
- Preserve the self-contained light SVG illustrations rather than applying a destructive color inversion. Print uses white paper and dark text.

## Recommended next, in priority order

1. **Group the documentation sidebar.** It currently mixes learning guides, SQL, storage internals, and project records in one long list. Suggested groups: Start here; SQL & playground; Engine internals; Integrity & recovery; Project records. Put SQL/playground near the top rather than below the durability sequence. Mark the SQL section as the current location when visiting a statement, while preserving exact-page `aria-current` on statement links.
2. **Use a deliberate mobile navigation disclosure.** At 390px the wrapping sidebar consumes much of the initial scroll before the article begins. A native disclosure with a clear “Documentation” label and current-page context would keep every destination available without making readers traverse the whole map first. Preserve no-JavaScript access and keyboard focus.
3. **Generate an “On this page” list from Markdown headings.** Long references and history already have heading IDs but no visible contents navigation. Reuse those IDs, expose a compact native disclosure on narrow screens, and avoid maintaining a second outline by hand.
4. **Give the homepage a shorter learning entry.** The shared README currently opens with instructions for starting the documentation server even when the reader is already on it. Keep Markdown as the source of truth, but lead with a short “Start with storage / Try SQL / Read the reference” sequence; move setup and exhaustive CLI examples further down or to a dedicated guide. Use headings and links, not a dashboard of decorative cards.
5. **Show the next useful destination.** Add curated related/next links to learning guides (storage → filesystem → pages → tables → queries), and an explicit SQL-reference parent link on statement pages. Do not imply a linear course through all references or mark visited pages as completed work.
6. **Review diagram presentation separately.** The light SVGs remain readable but visually prominent against dtools. If dark artwork is desired, author paired diagram palettes and test labels/arrows in both contexts; CSS filters cannot establish reliable contrast.

## Verification

- Focused documentation, Explain, and playground suites: **95 passed**, no failures or skips (Debug).
- Chromium smoke at **1440px and 390px**: homepage, types table, storage diagram, and playground have no document-level horizontal overflow. Parse and Explain succeed at both sizes; no page JavaScript errors.
- Emulated light OS appearance keeps the requested dtools theme; emulated print has a white page background.
- Desktop/mobile screenshots inspected; this is not a full accessibility audit, screen-reader test, or cross-browser certification. Full engine suite not rerun for this presentation-only change.
