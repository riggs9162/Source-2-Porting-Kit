# Source Backport visual rules

## Identity

Name: **Source Backport**. Purpose: **Source 2 → Source 1 asset porting**.
Always show the direction in the desktop identity or title; the name alone must
not carry the explanation. V4 describes the generation rather than the product.
The mark is two offset engine-number blocks joined by a return arrow. Its source
is `AppIdentity.DrawMark`; the window icon is rendered from it in the current
palette, and the executable icon is a small generated copy.

## Direction

The desktop is a workbench built with Avalonia: a navigation rail on the left,
the open page in the middle, and an activity bar along the bottom that follows
the running job. The rail holds the identity, **Home**, the tool groups
Materials, Models, and Sounds in that order (further categories follow
alphabetically, and empty groups are hidden), and an Application group with
Jobs, Add-ons, and Settings.

Running a tool never navigates away from it. The form keeps its values, a line
under it confirms the queued job, and the activity bar takes over the progress.
Pages are created on first use and kept while the window is open, so moving
between tools never loses input. Home starts work: one tile per tool, a setup
checklist for missing programs and failed add-ons, recent jobs, and the project.

Tool forms are generated from the parameter schema. Required inputs come first,
short inputs sit two to a row, lists and paths take a full row, and rarely changed
options fold under Advanced. Source lists offer files, folders, and a pack picker
so `vpk:` lines are picked rather than typed. Long forms split into named sections,
and an advanced option in a section folds inside that section. Each field can show a
short summary under it, with the full description behind a More link. A field that
depends on other fields appears only while one of them is on or filled in, and a size
or choice that depends on a tick sits inside that tickbox's tile. A tool can show a
live line beside Run, and Run stays disabled until the tool reports that it is ready.

## Palette and type

Graphite uses warm charcoal, muted stone text, and copper accents. Blueprint uses
deep slate and cyan. Paper uses pale stone, dark ink, and burnt orange. Accent
colors are personalizable. The palette is mapped onto every Fluent color slot, so
stock controls follow it; the native title bar is colored to match. Selection
uses a quiet tint; primary actions use a solid accent with a computed contrasting
foreground.

Use a system UI font and a monospace face only for paths, technical identifiers,
logs, and compact counters. Hierarchy comes from type size, weight, alignment, and
surface separation. Borders are thin and structural. Keep corners square.

## Interaction

Use flat rows, conventional forms, and lists for real tabular data. Keep the
hotspot rectangle list dense and readable. Preserve keyboard focus and accessible
names. Primary buttons indicate the next meaningful action. Appearance changes
update controls in place and persist locally.

Jobs is a master-detail workbench: status-striped job rows beside one surface
holding the selected job's progress, facts, actions, files, and log. Status always
appears as a word as well as a color. Work with no known fraction shows a still
hatch, not an animation. Rows update in place, so polling never moves the
selection or the reader's scroll position, and the log follows new lines only
while the reader is at its end.

Avoid decorative gradients, glass, large background imagery, oversized headings,
floating cards, and animation. Page factories, stream-based asset reads, and
disposal rules still govern resource use; appearance features do not create
hidden preview sessions.

## Validation

Render the pages and inspect them: Home, each tool form, Jobs with a finished
job, Settings, Add-ons, the Hotspot editor with a texture, and the Soundscape
port. Check dark and light palettes, custom accents, larger text, compact spacing,
keyboard navigation, and persistence across launch.
