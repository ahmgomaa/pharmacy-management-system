# UI system

Every screen is built from one shell, one screen template and one theme file. This page is the rule book, so a new screen looks like the existing ones without anyone re-deciding anything.

## Where things live

| Part | File | What it owns |
| --- | --- | --- |
| Theme | `src/Pharmacy.Desktop/Themes/Classic.xaml` | Every colour, font, metric and control style in the application. |
| Shell | `src/Pharmacy.Desktop/ShellWindow.xaml` | Menu bar on top, status band under it, the screen area, the status bar at the bottom. |
| Screen template | `src/Pharmacy.Desktop/Views/Controls/ScreenLayout.cs` (template in the theme file) | The four regions every screen fills. |
| Screens | `src/Pharmacy.Desktop/Views/*.xaml` | Only content: fields, grids, totals, buttons. |

## The shell

The top line is a classic drop-down menu bar: Sales, Purchases, Inventory, Shortages, Customers, Suppliers, Finance, Reports, Basic data, System, Help. Each drop-down holds the screens that belong to it and each item opens its screen.

Under the menu bar the status band carries the pharmacy name, branch, register, version, working date, clock, signed-in user, shift, connection state and the language toggle. The register is the till chosen on the sign-in screen, and the shift opens against that register's drawer. The bottom status bar repeats the working date, the clock and the current language.

The menu definition is the `MenuDefinition` table in `ShellViewModel`. Adding a screen means registering it in `ModuleRegistry` and adding one entry to a menu group; nothing else in the shell changes.

## The screen template

Every screen fills the four regions of `ScreenLayout`:

```xml
<controls:ScreenLayout>
    <controls:ScreenLayout.HeaderContent>  <!-- document fields --> </controls:ScreenLayout.HeaderContent>
    <controls:ScreenLayout.MainContent>    <!-- the grid -->       </controls:ScreenLayout.MainContent>
    <controls:ScreenLayout.TotalsContent>  <!-- totals strip -->   </controls:ScreenLayout.TotalsContent>
    <controls:ScreenLayout.ActionContent>  <!-- buttons + keys --> </controls:ScreenLayout.ActionContent>
</controls:ScreenLayout>
```

- **Header** holds the fields of the document the screen is about: invoice number, date, time, drawer, notes, receiver, supplier, user, customer. A field that has no model behind it is shown empty or disabled, never invented.
- **Main** is the grid, inside a sunken frame. Columns are typed: text left aligned, numbers right aligned in a left-to-right run so a decimal point lines up in Arabic too, dates in the short local format.
- **Totals** carries the figures the user checks before acting: subtotal, discount, net, paid, change, or expected cash and variance.
- **Action** carries the buttons, each labelled with its key, and the error line.

## Master data screens

The six Basic data screens share one shape and one dialog. `MasterListViewModel` in `Pharmacy.Desktop.Core`
holds the search, the grid rows, the totals strip and the New / Edit / Deactivate / Refresh commands, and
`MasterEditViewModel` holds the labelled fields, the inline error and Save / Cancel. `MasterDialog.xaml` is
the one window that draws those fields, so a new master screen is a view for the grid plus two small view
models, and its dialog looks and behaves like the other five without any new XAML.

A master record is never deleted. Deactivate flips its active flag through the same update route the dialog
uses, and the button reads Activate when the selected row is already stopped.

## Keys

The point-of-sale key map is fixed: F2 search, F3 customer, F4 discount, F6 alternatives, F8 hold or suspend, F9 pay or save, Esc remove the selected line. Every button shows its key in its label, and a button and its key call the same code path, so the two can never drift apart. The key map lives in `SaleKeyMap` in `Pharmacy.Desktop.Core`, off the Windows layer, so it is covered by unit tests.

## Formatting

- Money is `EGP 0.00`, two decimals, in a left-to-right run, right aligned.
- Quantities allow up to three decimals and drop trailing zeros.
- Dates are `yyyy-MM-dd`; times are `HH:mm:ss`; a receipt timestamp is `yyyy-MM-dd HH:mm`.
- Identifiers such as invoice numbers and bar codes are left to right even in an Arabic layout.
- Text is Arabic by default and the language toggle switches the same layout to English; nothing is rearranged, only translated.

## Look

The look is the classic grey counter application: form grey background, bevelled group frames, sunken white inputs with square corners, raised grey buttons that press in, dense grids with thin gridlines and grey raised headers, small system font. No rounded corners, no shadows, no gradients, no accent fills, no row striping.

Colours and metrics are not hard-coded in any screen. To change the look, change `Classic.xaml`: `AppBackgroundBrush`, `PanelBrush`, `BevelLightBrush`, `BevelDarkBrush`, `GridLineBrush`, `GridHeaderBrush`, `SelectionBrush`, `AppFontFamily`, `AppFontSize`, `SmallFontSize`, `GridRowHeight`, `GridHeaderHeight`.

## Adding a screen

1. Register the screen in `ModuleRegistry` with its id and title key.
2. Add its title key to `Loc` in both languages.
3. Build the view with `ScreenLayout`, filling the four regions.
4. Put the view model in `Pharmacy.Desktop.Core` so it is testable without Windows.
5. Add the screen to `docs/screens.md` and, if it is the first of its kind, to this page.
6. Add a screenshot to the harness and check the picture before calling it done.
