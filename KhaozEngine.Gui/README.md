# KhaozEngine.Gui

Immediate-mode and retained UI for KhaozEngine.

**Localized text:** the player-facing text sinks (the `Label` / `Button` widgets, `GuiSurface.Label` /
`Button` / `StatChip`, `Tooltip.Show`, `ContextMenu.Open` plus `ContextMenuEntry.Of`, `DropdownOption.Content`,
`ScrollablePanel.DrawHeader`, and `PopupPanel` - its `TitleContent` / `DismissContent` /
`PrimaryActionContent` plus the `PopupRow.Header` / `Stat` factories) take a `LocalizedText` (from
`KhaozEngine.App`) instead of a raw `string`. Pass a `StringId` (implicitly converts) for localizable copy, or
`LocalizedText.Raw("...")` for non-localizable text (names, numbers, debug). These sinks have no `string`
overload, so a bare literal is a compile error. The `KhaozEngine.Localization.Analyzers` analyzer (in the
`Game2D`/`Game3D` umbrellas) reviews each `LocalizedText.Raw` use. `IconButton`'s string argument is an
icon-atlas key, not player text, so it is unchanged. See the App package for
`StringId` / `LocalizedText` / `LocalizationContext`.

`GuiTheme.Use(GuiTheme theme)` returns an `IDisposable` that selects a value copy for the current async flow.
`GuiTheme.Default` reads the innermost scope, then the current process default. Its setter always changes
the process default. The nullable `Use(GuiTheme? theme)` overload rejects null with `ArgumentNullException`.
Controls that snapshot default colors at construction, such as `Toggle`, retain those colors after disposal.
Live readers such as `PatchNotesTheme` (used by `PatchNotesView`) and `PanelFrame` must be read or drawn inside
the desired scope. Already constructed live readers follow a newly entered scope and return to the enclosing
scope or current process default after disposal. Changing the process default still retunes unscoped live readers.
It does not restyle controls that already copied their default colors. Per-widget color overrides still apply.
This uses the same internal ambient primitive as localization and logging because all three select an
async-flow override over a process fallback. No package dependency is added.

Use `using (GuiTheme.Use(theme))` during construction for controls that snapshot defaults and during reads or
drawing for live readers, without swapping the process default. Scopes flow
across awaits and into child tasks, whose overrides and disposal cannot change parents or siblings. Dispose
in reverse creation order in each flow. Disposing an active outer scope throws `InvalidOperationException`
without changing selection. Repeating disposal after removal, or disposing a token absent from the current
flow, does nothing. Inherited copies dispose independently. Suppressed execution-context flow does not
inherit scopes. See [the ambient scope contract](../docs/USING-KHAOZENGINE.md#async-flow-ambient-scopes).

The opt-in rich-text adapters take `MarkupText`, built only from a `StringId`. It has no raw root factory.
Non-localizable names, numbers and input labels enter as `MarkupText.Of` arguments, which are formatted and
markup-escaped before insertion into the trusted catalog template.

## Horizontal snap strips

`SnapStrip` is the drawing-free choice for fixed-pitch horizontal content. It supplies clamped anchored
stops, elapsed-time easing, one-to-one pointer drag and nearest-stop release snapping. The caller owns
items, drawing, clipping, selection, localized text, arrows, wheel policy and tooltips. Use `PannableCanvas`
for a camera with pan and zoom, and `ScrollablePanel` for a drawn vertical list.

Call `Configure(bounds, itemCount, metrics)` and `CenterOn(index, animated: false)` on open. Call
`Update(pointer, input, dtSeconds, receivesInput)` on every open frame, even without hover or input
eligibility, after updating Pointer once and before lower pointer consumers. Existing easing continues
without input. Draw only `VisibleRange` inside a caller-owned scissor, then restore the clip before drawing
tooltips. Dim arrows using `CanStepPrevious` and `CanStepNext`, and wire their actions to `StepPrevious`
and `StepNext`. See the [complete caller example](../docs/USING-KHAOZENGINE.md#caller-drawn-horizontal-snap-strip).

`SnapStripMetrics(ItemWidth, ItemSpacing = 0, Anchor = 0.5f)` uses the same units as Pointer and drawing.
Pitch is width plus spacing, with no trailing gap or endpoint padding. `Anchor` is the finite fraction of
viewport width where the target item's centre sits, in [0,1]. Indices are zero-based, and `TargetIndex`
retains the requested logical item during easing (-1 when empty). Steps skip duplicate clamped stops.
Interior steps are one pitch, but endpoint steps can be shorter. Drag release chooses the nearest actual
stop, with lower-index ties, canonical index 0 at offset 0 and the last index at maximum scroll. Fitting
content preserves its logical anchor. Defaults are horizontal slop 8 and snap duration 0.18 seconds.

`CancelInteraction()` on close settles an active drag immediately and leaves independent easing intact.
Input loss, focus loss, capture, origin/current-point occlusion, nonfinite pointer positions and coordinate
mapping changes also cancel. Stale held contacts cannot restart before release, and committed drags stay
consumed through release. Public commands end contact ownership. Identical `Configure` calls are inert.
Translation cancels a drag but preserves idle offset and easing. Width, count or metrics changes settle the
clamped logical target immediately. Invalid configuration leaves all state intact.

## Pan, zoom and draggable sheets

`PannableCanvas.Update(InputManager, dtSeconds, hasKeyboardFocus, isBlocked)` consumes the full-frame
gesture contract through `GestureController` and `GestureOptions`. Update overlays first. The canvas
reserves itself after admission, clamps its Camera2D and reports accepted single taps through
`TryGetGestureTap(out world)`. Call `CancelGestures()` on view lifecycle changes. Its legacy
`Update(Pointer, wheelDelta)` retains immediate vertical wheel input and `TryGetTap` release hit testing.
Choose one path per frame. Both default canvas wheel policy to Pan. Full-frame Ctrl/Cmd+wheel requests
zoom, including wheel snap stops, while native magnify and command+precise zoom stay continuous.

`DraggableBottomSheet` accepts named `BottomSheetDetent` policies and `BottomSheetOptions`. Its
`Update(input, availableBounds, safeArea, bodyContentHeight, dtSeconds)` runs before lower maps and
owns body expand/scroll/collapse handoff without passing residual to them. Content height is body-only.
Detent resolvers receive total desired height including the handle. Every update runs every resolver, so a
resolver may read host state, and a changed result cancels held gestures and settles the same target ID.
`CurrentDetentId` is settled, `TargetDetentId` is selected, and `SetDetent`, `ToggleHandle` and
`CancelGestures` expose caller control.
`DetentChanged` is `Action<string>`, `Dismissed` is `Action`, and dismissal requires an explicit detent.
The host owns keyboard focus, localized body content, optional white texture, theme and batch lifecycle.
`Draw(batch, Action<Rect, float>)` clips the body and restores enclosing clips.
Pending body taps remain available to child buttons after the sheet update. Handles, committed drags and
cancellation consume associated left input through physical release, including emulated mouse contacts.
Visible and admitted sheet regions reserve lower maps, whose rejected starts stay rejected through release.

See [the authoritative consumer contract](../docs/USING-KHAOZENGINE.md#pan-and-zoom) for configuration,
source policies, units, ownership, examples and event/toggle details. The opt-in
[GestureInputProbe](../tools/GestureInputProbe/README.md) supplies owner-run device checks.

## Radial menu and source-target use

`RadialMenu` is a retained interaction menu anchored to a pointer or projected world position. It accepts one
through eight caller-ordered entries and an optional strip of zero through eight caller-defined choices. Entry
zero starts at twelve o'clock and ordering continues clockwise. The whole composition is clamped inside
`SafeBounds`, including its footer. Tags and icon ids are opaque caller values. Every title, entry label, detail,
choice prompt, quick-select label, and footer label are `LocalizedText` sinks that resolves and is retained when `Open` runs.

The footer has no built-in quantity, mode, or category meaning. Each entry remembers its own current footer tag.
`InteractionMode` defaults to `Immediate`, where selecting a wedge returns both tags in one
`RadialMenuSelection` and closes the menu. `EntryThenChoice` is the opt-in two-step flow. Selecting an enabled
wedge locks it without committing. An enabled footer choice then commits that locked entry and choice together.
Hover cannot change the lock, while selecting another enabled wedge replaces it. The footer is disabled until a
wedge is locked. The locked wedge stays highlighted. Its localized entry name appears above the optional choice
prompt passed to the five-argument `Open` overload. Centre text wraps and fits inside the padded circle.

Footer pointer hover highlights the actual enabled button independently of the remembered amount. Pass the
modifier snapshot to `Update(pointer, dt, quickSelect)` to commit an enabled wedge immediately with its retained
choice. While the modifier is held on a menu with footer choices, the centre previews the hovered entry, the
resolved `QuickSelectLabel`, and that entry's remembered choice without changing the lock or retained choice.
The preview follows pointer hover and clears when the pointer leaves a wedge, the modifier is released, or the
menu opens or closes. An unavailable entry shows its existing localized detail instead of the quick action and
choice. Menus without footer choices keep their ordinary centre text. The original pointer overload keeps normal
selection.

Assign a caller-owned `ContextMenu` to `EntryContextMenu` and configure its viewport to enable right-click entry
shortcuts. The context stays pinned to the entry that opened it and offers every footer choice. A fresh right tap
on another exposed enabled wedge retargets and reopens the context immediately. A gesture touching the popup keeps
popup priority, and pointer movement or an unavailable wedge cannot change the pinned entry. Set the localized
`QuickSelectLabel` before `Open` to add a final quick-select row showing the retained choice. Disabled choices stay
inert. The radial updates and draws the assigned context, and closes it when the wheel closes or reopens.

```csharp
enum InteractionAction : long
{
    Chop = 101,
    Examine = 102,
    Mark = 103,
}

static class FooterTag
{
    public const long Primary = 10;
    public const long Careful = 11;
    public const long Fast = 12;
}

RadialMenuEntry[] actions =
[
    new(Strings.Chop, (long)InteractionAction.Chop, ItemIcons.Hatchet,
        Detail: Strings.ChopDetail, InitialChoiceTag: FooterTag.Primary),
    new(Strings.Examine, (long)InteractionAction.Examine, ItemIcons.Search,
        Detail: Strings.ExamineDetail, InitialChoiceTag: FooterTag.Careful),
    new(Strings.Mark, (long)InteractionAction.Mark, ItemIcons.Pin,
        Enabled: canMark, Detail: Strings.MarkDetail, InitialChoiceTag: FooterTag.Primary),
];

RadialMenuChoice[] modes =
[
    new(Strings.Primary, FooterTag.Primary),
    new(Strings.Careful, FooterTag.Careful),
    new(Strings.Fast, FooterTag.Fast, Enabled: canUseFastMode),
];

var radial = new RadialMenu
{
    SafeBounds = safeBounds,
    InteractionMode = RadialMenuInteractionMode.EntryThenChoice,
};

if (pointer.IsRightTapIn(targetBounds))
{
    radial.Open(Strings.Actions, actions, pointer.Position, modes);
    pointer.ConsumeRightGesture();
}

radial.Update(input, dt, focused: true);

if (radial.WasChoiceChanged)
    currentModes[radial.ChoiceChange.EntryTag] = radial.ChoiceChange.ChoiceTag;

if (radial.WasSelected)
    QueueAction((InteractionAction)radial.Selection.EntryTag, radial.Selection.ChoiceTag);

radial.Draw(batch, white, font, icons);
```

The complete retained menu surface is:

```csharp
public readonly record struct RadialMenuEntry(
    LocalizedText Content,
    long Tag,
    string? IconId = null,
    bool Enabled = true,
    LocalizedText Detail = default,
    long InitialChoiceTag = 0);

public readonly record struct RadialMenuChoice(
    LocalizedText Content,
    long Tag,
    bool Enabled = true);

public readonly record struct RadialMenuSelection(long EntryTag, long ChoiceTag);
public readonly record struct RadialMenuChoiceChange(long EntryTag, long ChoiceTag);

public enum RadialMenuInteractionMode
{
    Immediate,
    EntryThenChoice,
}

public sealed partial class RadialMenu
{
    public RadialMenuMetrics Metrics { get; set; }
    public RadialMenuTheme Theme { get; set; }
    public Rect SafeBounds { get; set; }
    public RadialMenuInteractionMode InteractionMode { get; set; }
    public bool ShowEnabledEntryDetails { get; set; }
    public bool IsOpen { get; }
    public int HoverIndex { get; }
    public ContextMenu? EntryContextMenu { get; set; }
    public LocalizedText QuickSelectLabel { get; set; }
    public int ActiveIndex { get; }
    public bool WasSelected { get; }
    public RadialMenuSelection Selection { get; }
    public bool WasChoiceChanged { get; }
    public RadialMenuChoiceChange ChoiceChange { get; }
    public bool WasDismissed { get; }
    public Rect Bounds { get; }
    public string ResolvedTitle { get; }
    public string ResolvedChoicePrompt { get; }
    public string ResolvedQuickSelectLabel { get; }

    public void Open(
        LocalizedText title,
        IReadOnlyList<RadialMenuEntry> entries,
        Vector2 anchor,
        IReadOnlyList<RadialMenuChoice>? choices = null);
    public void Open(LocalizedText title, IReadOnlyList<RadialMenuEntry> entries,
        Vector2 anchor, IReadOnlyList<RadialMenuChoice>? choices, LocalizedText choicePrompt);
    public bool SetEntryChoice(long entryTag, long choiceTag);
    public bool Update(Pointer pointer, float dt);
    public bool Update(Pointer pointer, float dt, bool quickSelect);
    public bool Update(InputManager input, float dt, bool focused, PlayerIndex? player = null);
    public void Close();
    public void Draw(SpriteBatch batch, Texture2D white, SpriteFont font, IconAtlas? icons = null);

    public string ResolvedEntryLabel(int entryIndex);
    public string ResolvedEntryDetail(int entryIndex);
    public string ResolvedChoiceLabel(int choiceIndex);

    public static void ValidateEntryCount(int count);
    public static void ValidateChoiceCount(int count);
    public static (float Start, float End) WedgeAngles(
        int entryIndex, int entryCount, RadialMenuMetrics metrics);
    public static Vector2 ComputeCenter(
        Vector2 requestedCenter, Rect safeArea, int entryCount, int choiceCount, RadialMenuMetrics metrics);
    public static Rect ComputeBounds(
        Vector2 center, int entryCount, int choiceCount, RadialMenuMetrics metrics);
    public static int EntryAt(
        Vector2 point, Vector2 center, int entryCount, RadialMenuMetrics metrics);
    public static Rect ChoiceBounds(
        Vector2 center, int choiceCount, int choiceIndex, RadialMenuMetrics metrics);
    public static Vector2 LabelPoint(
        Vector2 center, int entryIndex, int entryCount, RadialMenuMetrics metrics);
}

public readonly record struct RadialMenuMetrics(
    float InnerRadius,
    float OuterRadius,
    float WedgeGap,
    float IconSize,
    float LabelScale,
    float DetailGap,
    float FooterGap,
    Vector2 FooterButtonSize,
    float Margin,
    float BorderThickness,
    Vector2 ShadowOffset,
    float SheenSpeed)
{
    public static RadialMenuMetrics Default { get; }
}
```

`RadialMenuTheme` is a settable class with public `Vector4` fields named `Shadow`, `Surface`,
`SurfaceHighlight`, `Border`, `BorderActive`, `Accent`, `Text`, `TextMuted`, `Detail`, `DisabledDetail`,
`Disabled`, and `Sheen`.
`RadialMenuTheme.Default` returns a fresh theme built from the ambient `GuiTheme.Default` values.

`Open` rejects duplicate entry or choice tags. An explicit nonzero `InitialChoiceTag` must identify an enabled
footer choice. Tag `0` selects the first enabled choice, or remains `0` when the footer is absent or every supplied
footer choice is disabled. An all-disabled footer accepts no pointer or navigation choice change. Disabled wedges
remain available for inspection but cannot be selected. When every entry is disabled, index zero remains
inspectable but no selection can occur.
`SetEntryChoice(entryTag, choiceTag)` changes retained state without raising `WasChoiceChanged`, which makes it
the restore or server-sync path.

`Update(Pointer, dt)` drives the pointer path. The gesture that opened the menu is latched and cannot select or
dismiss it. While open, `Bounds` is blocked through `Pointer`. In `Immediate` mode, a valid wedge tap selects and
closes, while a footer tap changes only the active entry and leaves the menu open. In `EntryThenChoice` mode, a
valid wedge tap locks or replaces the entry. A footer tap does nothing before the lock. After the lock it raises
`WasChoiceChanged` when the remembered choice changed, raises `WasSelected`, and closes. A press on a wedge and
release on the footer activates neither control. A release outside dismisses and consumes the gesture.
`Update(InputManager, dt, focused, player?)` keeps that pointer path and adds wrapping keyboard and gamepad
navigation. Left and Right move within the wheel or footer, Down enters the footer, Up returns to the wheel,
menu-select commits, and menu-cancel closes. In `EntryThenChoice` mode, menu-select first locks the focused entry.
Down becomes available after that lock, and menu-select on the footer commits and closes. Disabled choices are
skipped by navigation.

`WasSelected`, `Selection`, `WasChoiceChanged`, `ChoiceChange`, and `WasDismissed` are one-frame results cleared
by the next `Update`, including while closed. `HoverIndex` tracks the wedge under the pointer. `ActiveIndex`
tracks the current pointer or navigation wedge. In `EntryThenChoice` mode, the locked wedge and footer target stay
independent from that active hover. `Bounds` reports the complete live composition.
`ResolvedTitle`, `ResolvedEntryLabel`, `ResolvedEntryDetail`, and `ResolvedChoiceLabel` expose the strings retained
at the most recent open.

`RadialMenuMetrics` controls the two radii, wedge gap, icon and label sizing, detail and footer spacing, footer
button size, safe-area margin, border width, shadow offset, and sheen speed. `ComputeCenter`, `ComputeBounds`,
`WedgeAngles`, `EntryAt`, `ChoiceBounds`, and `LabelPoint` expose the exact pure geometry used by input and draw.
`Metrics` and `SafeBounds` stay live while the menu is open. A valid assignment immediately reclamps the menu from
the anchor requested by `Open`, updates `Bounds`, and invalidates the retained draw layout. A change after `Update`
also reserves the new bounds on that frame's pointer. A rejected assignment leaves both the property and open
layout unchanged.

All geometry helpers and `Open` apply the same validation. Every metric field and point coordinate must be finite.
The inner radius, icon size, detail gap, footer gap, margin, border thickness, and sheen speed are nonnegative. The
outer radius must exceed the inner radius, label scale and both footer button dimensions must be positive, and the
wedge gap must be nonnegative and smaller than one active entry's angular step. Rectangles reject negative or
non-finite dimensions. `ComputeCenter` and `Open` reject a safe area that cannot contain the complete wheel and
footer plus both margins.

`ShowEnabledEntryDetails` opts enabled entries into drawing their localized `Detail` compactly beneath the wedge
label. It defaults to false, so existing enabled entries keep their earlier output. Enabled under-label detail
uses `RadialMenuTheme.Detail`, whose default is the ambient muted text color. Disabled detail remains visible
without the option and continues to use `DisabledDetail`. The active entry still shows the same detail in the
centre whether the option is on or off.

`RadialMenuMetrics.DetailGap` now controls the vertical space between a wedge label block and its detail. The
field was previously validated and documented but unused by drawing. Its default is 2 pixels, matching the old
fixed spacing, so default disabled output is unchanged. Caller supplied values are used directly.

`RadialMenuTheme` carries the shadow, surface, highlight, border, accent, text, enabled detail, disabled tint and
alpha, disabled detail, and sheen colors. Its defaults derive from `GuiTheme.Default`. Disabled labels and icons
use `Disabled` directly. Backgrounds and borders take its
hue while retaining their source luminance, and multiply their source alpha by `Disabled.W`. Setting that alpha
to zero hides all disabled entry channels. `Draw` uses ordinary Render2D geometry. The centre plate has its own
shadow, translucent surface, inner highlight, and border, and remains visible when every entry is disabled.
Drawing performs no blur, refraction, distortion, or framebuffer sampling.

A menu without footer choices should use `Immediate` explicitly. This keeps a source or station picker on the
one-click path while recipe or amount menus opt into `EntryThenChoice`.

`GuiUseContext` carries one opaque source selection into a later target gesture. It draws nothing and has no
widget dependency, so callers can thread the same context between any pair of controls. This example starts from
one `SlotGrid` and completes on another:

```csharp
public readonly record struct UsePayload(object? Token, object? SourceId = null, int SourceIndex = -1);
public readonly record struct UseTarget(object? TargetId, int TargetIndex = -1);
public readonly record struct UseResult(UsePayload Source, UseTarget Target);

public sealed class GuiUseContext
{
    public bool IsActive { get; }
    public UsePayload Payload { get; }
    public bool WasCompleted { get; }
    public UseResult LastUse { get; }
    public bool WasCancelled { get; }
    public UsePayload CancelledPayload { get; }

    public void BeginFrame();
    public bool Begin(Pointer pointer, in UsePayload payload);
    public bool Complete(Pointer pointer, object? targetId, int targetIndex = -1, bool accepted = true);
    public bool CompleteIn(
        Pointer pointer,
        Rect bounds,
        object? targetId,
        int targetIndex = -1,
        bool accepted = true);
    public void Cancel();
}
```

The context fits ordinary widget code without an adapter:

```csharp
var use = new GuiUseContext();

// Per frame, before either widget handles its tap.
use.BeginFrame();

int sourceIndex = bag.Update(pointer);
if (sourceIndex >= 0 && bagItems[sourceIndex] is { } item)
{
    use.Begin(pointer, new UsePayload(
        Token: item,
        SourceId: bag,
        SourceIndex: sourceIndex));
}

int targetIndex = stations.Update(pointer);
if (targetIndex >= 0 && use.IsActive)
{
    bool accepted = CanUse(use.Payload.Token, stationItems[targetIndex]);
    use.Complete(pointer, stations, targetIndex, accepted);
}

if (use.WasCompleted)
{
    UseResult result = use.LastUse;
    ApplyUse(
        result.Source.Token,
        result.Source.SourceId,
        result.Source.SourceIndex,
        result.Target.TargetId,
        result.Target.TargetIndex);
}

if (input.IsMenuCancel(null, out _))
    use.Cancel();
```

`Begin` replaces any active source and consumes its gesture. `Complete` succeeds only when the context is active
and `accepted` is true. It consumes the target gesture, records a `UseResult`, clears the active payload, and
raises `WasCompleted`. Refusal returns false without consuming the gesture or clearing the source.
`CompleteIn(pointer, bounds, targetId, targetIndex, accepted)` adds the press-origin-safe rectangle test for a
bare target region. `Cancel` records `CancelledPayload`, raises `WasCancelled`, and clears the active source.
`BeginFrame` clears both result flags without clearing an active source.
`Begin`, `Complete`, and `CompleteIn` reject a null pointer before reading or changing context state.

The caller owns categories or paging beyond eight entries, every persisted choice or active-use state, and every
action produced from returned tags and payloads. The caller also owns source highlighting, target acceptance,
feedback, and cancellation policy. The engine never interprets or serializes the opaque values.

## Retained chat

`ChatHistory` holds a bounded list of `ChatEntry` values. Adjacent entries collapse only when their kind,
source key and collapse key match. The latest entry supplies the timestamp, author, content and ownership,
while `RepeatCount` records how many were collapsed. Author and content use `LocalizedText`, so catalog text
and explicit raw player names or messages stay distinguishable.

An entry can opt into trusted localized semantic colour markup by passing `MarkupText` instead of
`LocalizedText` to the additive constructor. Catalog templates use `[name]...[/]`, may nest spans, and write
`[[` for a literal `[`. `MarkupText.Of` culture-formats and escapes every argument before insertion, so player
names and other caller values cannot introduce tags. `ChatBoxTheme.InlineStyles` maps names to colours. A missing
mapping inherits the entry colour, and malformed markup is drawn literally. Ordinary entries stay on the plain
text path.

`ChatBox` draws that history with wrapping and scrollback, optional local timestamps, own and system message
colours, and a single-line composer. Enter opens the composer, a later Enter submits trimmed non-empty text,
and Escape clears and closes it. `Update` reserves the full `Bounds` through `Pointer`, including movement and
wheel input over the box. Call it before world picking and draw it with the same white texture used by the
other retained widgets. Sparse history stays at the top of the history viewport by default. Set
`HistoryAlignment` to `ChatHistoryAlignment.Bottom` when sparse rows should grow upward from the bottom. Full
and overflowing histories keep the existing layout and scrolling. A history at its last line stays there when `Bounds`
changes its height. With a theme only whole rows are drawn, and at
the end of an overflowing history the space that is left over lies above the first row, not under the last. The composer stays internal. Configure the
chatbox through these public `ChatBox` properties:

```csharp
public ChatHistoryAlignment HistoryAlignment { get; set; }
public LocalizedText ComposerPlaceholder { get; set; }
public LocalizedText ComposerPrefix { get; set; }
public int MaxInputLength { get; set; }
```

`HistoryAlignment` defaults to `ChatHistoryAlignment.Top`. `ComposerPlaceholder` resolves lazily through the
current localization catalog and defaults to empty. `ComposerPrefix` does the same and forwards to the internal
`TextInput.PrefixContent`. The prefix is presentation only, so it cannot be edited and does not count toward
`MaxInputLength`.
`MaxInputLength` defaults to 32 and rejects zero or negative values. Lowering it reclamps any existing composer
text immediately through the normal `TextInput.SetText` path.

```csharp
using System;
using KhaozEngine.App;
using KhaozEngine.Gui;
using KhaozEngine.Gui.Chat;
using KhaozEngine.Primitives;

var history = new ChatHistory(capacity: 100);
var chat = new ChatBox(history, new Rect(16, 420, 460, 284), font)
{
    HistoryAlignment = ChatHistoryAlignment.Bottom, // Optional. Top is the default.
    ComposerPlaceholder = Strings.ChatPlaceholder,
    ComposerPrefix = LocalizedText.Of(Strings.ChatPlayerPrefix, playerName), // Optional localized prefix.
    MaxInputLength = 160,
    ShowTimestamps = settings.ShowChatTimestamps,
    Submitted = SendNearbyChat
};

history.Add(new ChatEntry(
    DateTimeOffset.UtcNow,
    SourceKey: senderId,
    Author: LocalizedText.Raw(senderName),
    Content: LocalizedText.Raw(message),
    CollapseKey: message,
    Kind: ChatEntryKind.Ordinary,
    IsOwn: senderId == localPlayerId));

chat.Theme.InlineStyles = new InlineTextStyles(
    new InlineTextStyle("emphasis", chat.Theme.OwnText),
    new InlineTextStyle("key", GuiTheme.Default.AccentBright));
history.Add(new ChatEntry(
    DateTimeOffset.UtcNow,
    SourceKey: "loot",
    Author: null,
    Content: MarkupText.Of(Strings.ChatLootFound, itemName, bindingName),
    CollapseKey: itemId,
    Kind: ChatEntryKind.System,
    IsOwn: false));

chat.Update(pointer, input, dt);
chat.Draw(batch, white);
```

- `GuiSurface` - immediate-mode UI for a `Run`-loop game: `Begin(batch?, pointer)` then `Panel`/`Label`/`Swatch`/
  `Button`->bool/`Slider`/hover, with a `PointerCaptured` click-through gate. `FocusNavigator` drives
  keyboard/gamepad menu focus. The text sinks (`Label`/`Button`/`StatChip`) take an optional trailing
  `float scale = 1f` that scales the label only (rect + hit-test unchanged), so one shared font renders at many
  sizes for pixel-parity, and defaults to `1f`, so unscaled callers are byte-identical. `StatChip`'s "label  value"
  text is memoized per surface (keyed on the resolved label/value content), so a HUD stat chip redrawn every
  frame with an unchanged value (health, ammo, gold sitting steady) is a lookup, not a fresh string every draw.
- `ScreenStack` - owns a stack of `Screen`s. Routes input top-to-bottom (input-consumption + modal layering,
  the click-through model), draws bottom-to-top, drives transitions. Exposes a shared `InputManager` (menu nav +
  action mapping; screens read `Manager.InputManager` to drive `FocusNavigator` and the keyboard/gamepad widget
  overloads), its `Pointer` (== `InputManager.Pointer`, so pointer-only and manager-driven widget updates share
  one click-through gate), and the raw `InputState`. Screens are ordered by `DrawOrder` ascending with a stable
  insert, so equal-`DrawOrder` screens keep insertion order and `Screens[^1]` is the visually-topmost.
  `Remove` unloads the screen and leaves it in the terminal `Hidden` state with its exit request cleared, so a
  screen pulled out mid-frame (its own transition-off completing, or another screen's `Update` removing it)
  cannot get one more `Update` out of the loop's scratch copy after its content is gone. Re-adding that same
  instance remounts it and re-runs its entry transition.
  `AdvanceTransitionsBehindModal` is an opt-in flag, false by default. When true, screens below a modal update
  break advance transition-on and transition-off clocks without receiving input or running `Screen.Update`.
  Finished transition-off screens are removed normally while covered.
  `PressBeganOverUi` carries the press-origin invariant across the UI boundary: true while the current gesture
  began over a region the screens had reserved, latched at the press and held until the next fresh press. The
  stack drives its own pointer, so a reservation here is invisible to a game's world-picking pointer, and there
  is no rect that means "the whole screen stack" (its rect is the window, which contains every tap). A game with
  a modal screen over a 3D world gates its world pick on it,
  `if (!stack.PressBeganOverUi && worldPointer.IsTapIn(bounds))`, so the release that dismisses a login screen
  does not also walk the player. Evaluated after the screens reserve, on the press frame rather than the release
  frame, since by the release the screen that was in the way has usually closed. Left button only.
- `Screen` - base UI surface: `Update(dt, receivesInput)` (returns whether it consumed input) + `Draw(SpriteBatch)`,
  with `DrawOrder` / `PassUpdateThrough` / `AlwaysReceivesInput` / transitions. **The dormant-overlay trap:** a
  screen that stays mounted all the time but is only sometimes showing something MUST return `false` from
  `Update` while dormant (received input != consumed it), or it silently blocks every screen below for as long as
  it sits in the stack. `UpdateOverlayScreen` is the reference implementation (recomputes `PassUpdateThrough` from
  whether it must be modal each frame, a required update or the apply step rather than mere visibility, and returns
  consumed only when modal or when its trigger or its dismiss fired). See `Screen.Update`'s XML doc and
  `docs/USING-KHAOZENGINE.md` for the full contract.
- `IScreenComponent` + `ScreenComponentList` (13.7.0) - the composition unit BELOW `Screen`, mirroring what
  `Ecs.ISystem` is below `World`. A component is one HUD element / overlay / input controller / presenter:
  `bool Update(dt, receivesInput, bounds, input)` + `void Draw(batch, bounds)`, with `LoadContent`/`UnloadContent`
  as DEFAULT interface members so a component owning no assets omits them. A host holds a `ScreenComponentList`
  and fans out to it once per lifecycle moment, so a screen's size stops being a function of how many
  collaborators it has. Registration order IS z order (first added draws underneath and is offered input last),
  `Update` runs top-down and stops at the first component that consumes input, `Draw` runs bottom-up: the same
  routing `ScreenStack` applies between screens, one level down, guarded latch included. **The `Update` bool means
  CONSUMED INPUT, not "am I visible"** - the same dormant-overlay trap as `Screen` above, one level down, and a
  component that returns a bare `true` starves every component below it and then every screen below its screen.
  `bounds` is a per-call parameter rather than a property, so a host that re-reads its viewport each frame needs no
  resize hook. It is an INTERFACE, not a base class, so a consumer keeps its own domain base and adds this on top.
  Not a widget layer: the retained widgets and `GuiSurface` are still the leaf level and a component typically owns
  several of them. `Screen` itself is unchanged, hosts compose the list as a field.
- **Theming (`GuiTheme` + `GuiStyle`).** Since 10.11.0 the default widget look is crisp: a neutral-dark palette
  with a blue accent, subtle 3px corners, and 1px hairline borders (no shadow/gradient/glow). `GuiTheme` is the
  central semantic palette for control defaults and live readers (`Surface`/`Accent`/`Border`/`Text`/... plus
  `CornerRadius`/`BorderThickness`). `SelectionFill` is the fill under a selected row (a list's current item, a
  `Dropdown`'s chosen option) and `FocusFill` the fill under the keyboard cursor row, a shade under it. The
  `Dropdown` used to hardcode that pair, so a rebranded palette still drew a blue selected row. Both presets
  carry the same two values, so `GuiTheme.Legacy` does not move either row. Set
  `PrimaryFill`, `PrimaryHover`, `PrimaryPress`, `PrimaryBorder`, and `PrimarySelectedFill` to
  rebrand `GuiStyle.Primary`. The parallel `ActiveFill`, `ActiveHover`, `ActivePress`, `ActiveBorder`,
  `ActiveText`, and `ActiveSelectedFill` fields drive `GuiStyle.Active`. Both built-in themes retain the prior
  preset values, and `GuiStyle.Legacy` plus `GuiStyle.Modern` remain independent. Set the ambient
  `GuiTheme.Default` once at startup (before building widgets) to
  rebrand the whole UI. Set it to `GuiTheme.Legacy` to keep the pre-10.11.0 flat blue-grey look. Controls that
  snapshot defaults retain them. Live readers such as `PatchNotesTheme` and `PanelFrame` follow the theme at
  read or draw time, including runtime retuning and the current scope. `GuiStyle` carries
  the button palette + the modern-affordance knobs, with presets: `Default` (crisp, == `Primary`), `Secondary`
  (muted), `Danger` (red), `Active` (bright-accent selected), `Modern` (rounded + glow + shadow), and `Legacy` (the
  exact old flat button). Per-widget colour fields still override the theme. Alongside the single `Border` and
  `Text`, a style can carry per-state tints: `HoverBorder` / `PressBorder` / `DisabledBorder` and `HoverText` /
  `PressText`, each a `Vector4?` defaulting to `null` = fall back to `Border` / `Text` (so a style that sets none
  renders exactly as before). `ResolveBorder` / `ResolveText` are the pure resolvers behind them: `SelectedBorder`
  still wins outright for the border and `DisabledText` for the text, then press, then hover. `Faded(opacity)`
  returns a copy with every colour's alpha scaled (the optional tints only when set, plus the shadow and glow), the
  shared fade behind `Button.Opacity` and `TabBar.Opacity` and callable from a consumer's own widget.
- **Texture skinning (`GuiStyle.Skin`, family-wide).** `GuiStyle` has an optional `Skin` (a `GuiSkin`, default
  `null` = today's flat GuiDraw primitives, byte-for-byte). Set it and EVERY widget that fills through
  `GuiDraw.FillStyled` (Panel, Button, ProgressBar, TextInput/NumberField, ScrollablePanel, Dropdown, PopupPanel,
  SlotGrid, TreeView, ...) renders a nine-slice sprite frame instead of the flat fill. `GuiSkin` rides the same
  `Texture2D` + source-UV mechanism as `IconAtlas`: a `Texture` (or atlas sub-region via `Source` + its pixel size),
  four source-pixel `Inset*` values, and `Center` (`GuiSkinCenter.Stretch` default, or `Tile`). Build one with
  `GuiSkin.NineSlice(texture, inset)` / `NineSlice(texture, l, t, r, b, center)` for a whole texture, or
  `GuiSkin.FromAtlas(...)` for one cell of a shared atlas. The four corners keep their source-pixel size (never
  scaled) while the edges + centre stretch or tile; when the destination is too small for both opposing corners the
  destination insets scale down proportionally so the corners just meet. The resolved state colour multiplies OVER
  the skin as a tint (set the style's `Fill` to white for the skin's native colours, `Hover`/`Press` as tints -
  per-state skins are a future extension, not per-state today). A skinned frame owns the silhouette, so the
  procedural `CornerRadius`/border is skipped, but `ShadowSize` still draws its drop shadow underneath.
  Interior content respects the frame through the shared seam `GuiStyle.ContentInsets(bounds)` /
  `ContentRect(bounds)`: skinned = the skin's `GuiSkin.DestinationInsets` (exactly what the nine-slice paints,
  including the too-small clamp), unskinned = the uniform `BorderThickness` (unchanged). `ProgressBar.InnerBounds`
  rides it (a skinned bar's fill sits inside the frame), `TextInput`/`NumberField` pad their text past a frame
  thicker than their fixed pad, and caller-painted content (`SlotGrid.DrawSlotContent`) can call `ContentRect` on
  the slot rect to stay inside the frame.
- Core widgets, all bounds-aware over `Pointer` (press-origin click-through invariant), drawn with a 1x1 white
  texture + `SpriteBatch`:
  - `Button` - click via `IsTapIn`, hover/press visuals. `LabelScale` (default `1f`) scales the caption only
    (`Bounds` and the hit-test are unchanged), forwarded into the shared `GuiDraw.DrawButton`. `Opacity`
    (default `1f`) fades the whole button for a host transition via `GuiStyle.Faded`, so fill, border, label,
    drop shadow and hover glow fade together and `0` paints nothing.
  - `Label` - non-interactive text, aligned (left/center/right) and optionally word-wrapped, via `TextLayout`; a
    `Scale` field (default 1) uniformly scales the drawn text.
  - `Panel` - filled/bordered container; `BlocksPointer` reserves its region so lower layers skip hit-testing under it.
  - `Slider` - horizontal track; a drag started from inside jumps + tracks the value 0..1. `WasChanged` mirrors the
    `Update` return for callers that inspect it later in the frame; `Opacity` fades the whole slider for a host transition.
  - `Toggle` - two-state switch flipped by a valid tap; fires `OnChanged`. `WasToggled` mirrors the `Update` return;
    `Opacity` fades the whole toggle for a host transition.
  - `SlotGrid` - a grid of uniform slots (hotbar / inventory / equipment) over `Pointer`. `Bounds`.X/Y is
    the origin, and the footprint is derived from `Columns`/`SlotWidth`/`SlotHeight`/`Spacing` and the slot `Count`
    (read `ContentSize`
    / `ContentBounds`). Set nullable `VisibleBounds` to the same region passed to the caller's scissor when the
    grid is inside a clipped panel. Drawing, slot lookup, hover, presses, taps, drag sources and targets, and pointer
    reservation then visit only slots that intersect the visible region. The caller's scissor clips partially
    visible slots. Null keeps the full-grid behavior. A slot is square by default and `SlotSize` is the shorthand that writes both axes (reading
    it returns `SlotWidth`), so a panel drawing item NAMES rather than icons sets `SlotWidth`/`SlotHeight` apart for
    a wide, short cell. Each slot hit-tests through the press-origin invariant, and `HoveredSlot`/`PressedSlot` expose the
    live index (-1 = none) and a valid tap fires `OnSlotClicked` (and `Update` returns the index). The right button
    gets the same press-origin treatment: a valid right tap sets `RightClickedSlot` and fires `OnSlotRightClicked`,
    which is what a per-slot context menu hangs off, and it never changes the `Update` return. Empty slots draw a
    themed frame; the caller paints icons/counts through the `DrawSlotContent(index, rect, batch)` hook and optional
    per-slot `KeybindLabels` (raw input-token glyphs). `SlotRect(i)`/`SlotAt(point)` are pure geometry. `Opacity`
    fades the whole grid. Built-in slot content is available too: set an `IconAtlas` on the grid and hand each
    slot a `SlotContent` (icon id, tint, cooldown fraction 0..1, stack count, disabled flag) through
    `SetContent`/`ClearContent`/`ClearAllContent`. `Draw` then paints, per slot, the icon (greyed when disabled),
    a radial cooldown sweep (12 o'clock clockwise, boundary along the slot edge), and the stack count
    bottom-right, between the slot frame and the `DrawSlotContent` hook (so custom painting still composes on
    top). Content is stored sparsely, so it survives `Count` changes. Two knobs let a game override what the
    built-in painter draws without giving it up: `CountFormatter` (a `Func<int, SlotContent, string?>` invoked as
    slot index + content, its return drawn verbatim in place of the raw `Count`, invoked for every slot with
    content regardless of `Count` so a formatter can suppress or show a zero count on purpose, null keeps today's
    "digits only when `Count` is greater than zero" behaviour) and `FallbackIconId` (an icon id drawn when a
    slot's `IconId` is set but the atlas cannot resolve it, for a roster that names icons the atlas has not
    registered yet. A null `IconId` never falls back, it still means no icon). The immediate-mode `GuiSurface`
    exposes the same primitives standalone: `Image` (an arbitrary texture, bypassing the icon atlas) and
    `CooldownOverlay` (the radial sweep). Drag-and-drop is opt-in through the `Update(Pointer, GuiDragContext?)`
    overload (below): `BeginDragPayload(slot)` makes the grid a source (return null for a slot that cannot be
    picked up), `CanAcceptDrop(slot, payload)` makes it a target and refuses before the release,
    `DropTargetSlot`/`DropTargetAccepted` drive the drop highlight, `DroppedSlot`/`DroppedPayload`/`OnSlotDropped`
    report a commit, and `DraggingSlot` is the origin slot for the life of the drag (dim it while its contents
    are in the air). `PressOriginSlot` is the slot the held press BEGAN in and, unlike `PressedSlot`, survives the
    pointer leaving that slot.
  - `GuiDragContext` - drag-and-drop that SPANS widgets (pick an icon out of one `SlotGrid` slot, drop it on
    another grid, an equipment rack, or a bare "destroy" rect). One live drag at a time, in its own object the
    participating widgets consult rather than state on any one of them. Per frame: `BeginFrame(pointer, dt)`,
    your widget updates, `EndFrame()`, then `Draw(batch, white, font)` last so the ghost floats over everything.
    A `DragPayload` carries an OPAQUE game `Token` the engine never inspects (same discipline as `SlotContent`)
    plus `SourceId`/`SourceIndex` and an optional `DragGhostPainter`. A target calls
    `OfferTarget(id, index, accepted)` every frame the drag hovers it, so a refusal shows BEFORE the release
    (`ShowRejectOverlay`) instead of being accepted and undone. The first offer of the frame wins, matching
    `ScreenStack`'s top-to-bottom routing. `OfferTargetIn(rect, ...)` hit-tests for you, which makes a bare rect a
    drop target with no widget. A commit sets `WasDropped`/`LastDrop` and fires `OnDropped`. A release over
    nothing (or `Cancel()`, the Escape path) sets `WasCancelled` and eases the ghost back to its source rect over
    `ReturnDuration` (0 disables). Grabbing calls `Pointer.ConsumeGesture`, so the release that drops cannot also
    tap what is underneath. `DragThreshold` (6 px, matching `TreeView`) is the shared arm rule via
    `ShouldBeginDrag`. `TreeView`'s own reorder is a different gesture and stays as it is: same-widget ordinal
    reorder is `TreeView`, cross-widget payload transfer is this.
  - `ProgressBar` - a thin fill bar (health / XP / cast / load / charge pips). `Fraction` is clamped 0..1; the accent
    fill (`FillColor`) sits inside the border frame, the track is `TrackColor`, and corners/border/skin come from
    `Style`. `FillDirection` picks the edge the fill grows FROM: `LeftToRight` (default, today's look), `RightToLeft`,
    `BottomToTop`, or `TopToBottom` (the last two make a vertical bar). Set `SegmentCount` > 1 (default 0/1 = one
    continuous fill, unchanged) to split the bar into equal segments separated by `SegmentSpacing`:
    `SegmentFillMode.Continuous` clips the proportional fill into each segment so the gaps read as ticks (xp / cast
    bars), `SegmentFillMode.Discrete` lights a whole segment only once the fill fully covers it (combo points /
    ability charges). Segmentation composes with every `FillDirection` (a vertical pip stack works). Optional centered
    `OverlayText` (a `LocalizedText`, so a caption localizes; wrap a number/percentage in `Raw`) stays centered in
    `Bounds` regardless of direction. `FillRect`/`InnerBounds`/`SegmentRects()`/`FilledSegmentCount` are pure geometry;
    non-interactive (no `Update`). `Opacity` fades the whole bar, and `OverlayTextScale` (default `1f`) scales the
    overlay caption only, so a thin readout bar can carry a small label without shrinking the bar.
  - `NumberField` - numeric field for editor inspectors, driven by `InputManager` (needs the keyboard). A drag
    started inside scrubs `Value` by `DragScale` value units per pixel (grab-gated, so it keeps tracking off the
    widget). A tap under 3 draw units of travel, with no real value change already scrubbed this gesture, opens
    typing mode (`TextEntry` with a digits/one-minus/one-dot filter validated against the buffer TextEntry is
    accumulating THIS call, so a multi-key frame or a paste admits at most one dot, not the stale pre-frame
    buffer). Enter commits (parsed, clamped to [`Min`, `Max`], rounded to `Decimals`), Escape cancels, and a tap
    outside commits like Enter. Disabling the field while it is editing also cancels (buffer discarded, `Value`
    unchanged), never commits. `Value`'s setter clamps to [`Min`, `Max`] on every assignment, not only through
    `SetValue` - a direct write (e.g. a host polling in an external value) now always displays clamped without
    raising `WasChanged`/`OnChanged`. `WasChanged` mirrors the `Update` return. `Opacity` fades the field for a
    host transition. `IsScrubbing` mirrors the grab-gate (true from the inside press to the release, even once the
    cursor strays off the widget) and pairs with `IsEditing`, so a host like `PropertyGrid`'s `FloatRow` can skip
    its external-value poll while either is true instead of stomping a live gesture. `GestureEnded` fires once a
    scrub that moved `Value` releases, or a typed edit commits (never on a cancel), so a host can seal an undo
    gesture at the same boundary. `CancelEdit()` exits typing mode without committing, leaving `Value` at its
    pre-edit value (the same path Escape takes, made directly callable), the hook a host uses to close an
    in-progress edit it is tearing down. Typing accepts numpad (keypad) keys the same as the top-row keys - digits,
    dot, minus - and the FIRST keypad keystroke ends the select-all seed exactly like a top-row one (replace the
    seeded value, not append to it).
  - `Dropdown` - trigger + option list (opens below by default), two-phase draw (`Draw` trigger / `DrawOverlay` list last).
    `DropdownOption` is `(LocalizedText Content, int Value)`, so a settings selector (difficulty, display mode,
    quality) localizes through a `StringId` and a bare literal no longer compiles at that sink. `SelectedLabel` is
    the resolved string and `SelectedContent` the unresolved value.
    Opt-in (default off): `ShowChevron` draws an up/down caret reflecting the open state; `Opacity` fades the whole
    dropdown for a host transition. `TextScale` (default `1f`) scales the trigger label AND every option row's
    label, text only: the rects, the row fills, the chevron and the hit-testing are unchanged. Pointer actions
    that open, close, select or dismiss consume their gesture, so controls behind the trigger or open list cannot
    act on the same release.
    Set optional `PopupViewport` to the logical canvas rectangle before update and draw to keep the popup
    inside it. The trigger stays fixed. The list prefers below when it fits, otherwise above when it fits,
    otherwise the side with more room. Its width clamps to the canvas. Tall lists scroll by wheel without
    shrinking text, with a scroll indicator and scissored rows. `PopupBounds` reports the resolved list,
    `FirstVisibleIndex` and `VisibleOptionCount` report intersecting rows, including partial edge rows.
    `OptionBounds(i)` reports only a row's visible hit area, or the empty default rectangle when fully
    offscreen. Opening reveals the selection and keyboard navigation reveals the highlight. Idle updates
    preserve wheel position. A press is cancelled if its row scrolls, layout changes or pointer coordinates
    change before release, including when the original layout is restored later in the gesture.
    `Update(pointer, wheelDelta)` adds wheel scrolling, with positive values scrolling up. `Update(pointer)`
    remains available without wheel input. `WheelConsumed` resets on each update and is true for nonzero
    wheel input over a bounded open popup, including at a scroll limit. Update the popup before parent
    content and pass `input.State.WithoutScroll()` to the parent when this flag is true. The InputManager overload
    routes bounded wheel input through the pointer path and keeps it out of keyboard/gamepad navigation,
    even when the wheel is outside the popup. Real keyboard/gamepad input still works on a wheel frame.
    A null `PopupViewport` preserves legacy geometry, option bounds and wheel-as-menu navigation.
  - `TabBar` - tab bar / segmented control with exactly one active tab. The original
    `IReadOnlyList<LocalizedText>` constructor keeps one row of evenly split tabs. The `TabBarItem` overload adds
    per-tab `Enabled` state. Disabled tabs use the style's disabled colours and swallow taps without changing the
    selection. Positive `TabWidth` and `TabHeight` opt into fixed-size layout. `Columns` controls left-to-right
    wrapping and `Spacing` sets both gutters. `ContentBounds` reports and reserves the resulting footprint.
    `ActiveIndex` is settable to restore or persist selection without raising the change signal. Active tabs use
    `ActiveStyle` (`GuiStyle.Active`), inactive tabs use `InactiveStyle` (`GuiStyle.Secondary`), and `TabRect(i)`
    exposes the active layout. `TextScale` scales every label only. `Opacity` fades the whole bar.
    Four additive knobs carry a side panel's two-row strip, each defaulting to the shipped behaviour so no
    existing bar moves. `BlockAlign` (default `GuiAlign.Left`) places the wrapped BLOCK of fixed-size tabs inside
    `Bounds`, so `GuiAlign.Center` gives two rows of five centred in a wider band, and `ContentBounds` follows it
    rather than staying behind at the left edge. `AllowNoActiveTab` (default false) opens `ActiveIndex` down to
    `TabBar.NoActiveTab` (-1) for a collapsed panel that draws its strip with no panel behind any tab. A tap from
    -1 activates the tapped tab and reads as a change, a disabled tab still swallows its own tap, the order the
    opt-in and the -1 are assigned in does not matter, and clearing the opt-in puts the bar onto the first tab. There is no keyboard or focus navigation on a tab bar to answer
    for, and the roster is fixed at construction, so nothing can strand the index. `BlocksPointer` opts out of
    the `ContentBounds` reservation. It defaults TRUE, unlike `Panel.BlocksPointer` and like
    `ScrollablePanel.BlocksPointer`, because a tab bar is a leaf control that has always reserved its own region.
    `DrawMode` (default `TabBarDrawMode.Button`, the shipped draw) switches a fixed-size strip to
    `TabBarDrawMode.Flat`: a flat fill, a one-unit border and a centred label truncated to the tab, coloured from
    `FlatTheme`, which the bar captures off the ambient `GuiTheme` at construction (`TabFill` / `TabActiveFill`
    and the surface, border and text slots around them). The even-split layout ignores the mode, since its tabs
    abut with no gutter and a per-tab border would double every interior seam.
  - `TabStrip` + `TabStripMetrics` - the tab arithmetic as pure statics, callable with NO widget instance, for a
    consumer that hit-tests a strip without retaining one. `TabStrip.TabRect(band, index, count, metrics)`,
    its inverse `TabStrip.TabAt(band, point, count, metrics)` (-1 for a gutter between tabs and for anywhere off
    the block), `TabStrip.BlockRect(band, count, metrics)` for the footprint, and `EvenTabRect` / `EvenTabAt` for
    the even-split layout. `TabStripMetrics` is the shape those take (tab width, tab height, spacing, columns,
    alignment), a caller value rather than theme fields, for the reason `PanelFrameMetrics` is one. `TabBar.Metrics`
    hands a live bar's shape over, and `TabBar.TabRect` / `TabBar.ContentBounds` call straight into these, so an
    instance and a static hit test cannot drift apart.

    ```csharp
    // A collapsed side panel's strip: two centred rows of five, flat, with nothing active.
    var strip = new TabBar(tabs, font, PanelFrame.StripRect(bounds, stripHeight: 56f))
    {
        TabWidth = 56f, TabHeight = 26f, Columns = 5, Spacing = 4f,
        BlockAlign = GuiAlign.Center,
        DrawMode = TabBarDrawMode.Flat,
        AllowNoActiveTab = true,              // either order works: the bar remembers -1 was asked for
        ActiveIndex = TabBar.NoActiveTab,
        BlocksPointer = false,                // the window already reserves its own bounds
    };

    // Per frame, after laying the window out:
    strip.Bounds = PanelFrame.StripRect(bounds, stripHeight: 56f);
    strip.Update(pointer);
    if (strip.ChangedThisFrame) OpenPanel(strip.ActiveIndex);
    strip.Draw(batch, white);

    // The same rects with no widget in hand:
    int hovered = TabStrip.TabAt(strip.Bounds, pointer.Position, tabs.Count, strip.Metrics);
    ```
  - `SnapStripGeometry` + `SnapStripMetrics` - pure fixed-pitch horizontal geometry. `ContentWidth`,
    `MaxScroll`, `CenterOffset` and `NearestIndex` provide anchored stops. `ItemBounds` returns full item
    rectangles, `IndexAt` uses half-open viewport and item bounds (-1 outside or in gaps), and `VisibleRange`
    returns `(First, Count)` including partially visible items. `SnapStrip.ItemBounds`, `ItemAt`, `VisibleRange`,
    `ContentWidth` and `MaxScroll` use these same statics at the displayed offset. `HoveredItemIndex(pointer)`
    also checks the last update's input eligibility and current hover occlusion. `SnapStripMotion` exposes
    the same drawing-free motion model for callers with their own input adapter.
  - **Keyboard/gamepad control (opt-in, additive)** on `Toggle`/`Slider`/`Dropdown`: each has an
    `Update(InputManager, bool focused, PlayerIndex? = null)` overload that layers `InputManager` menu actions on
    top of the pointer path (only when `focused`), mirroring `FocusNavigator`. So a settings row is fully
    keyboard/gamepad-navigable without a `MenuEntry` shell. The pointer-only `Update(Pointer)` overloads are
    unchanged. Toggle: select flips, next/previous force on/off (`Flip()`/`Set(bool)` primitives). Slider:
    next/previous nudge `Value` by `NudgeStep` (default 0.1; `Nudge(float)` primitive). Dropdown: closed, select
    opens and next/previous cycle in place; open, up/down move `HighlightedIndex`, select commits, cancel closes
    (`Open`/`Close`/`HighlightNext`/`HighlightPrevious`/`CommitHighlight`/`StepSelection` primitives, `Wrap` flag,
    `FocusColor` for the highlighted row). The pointer path never activates the highlight, so its overlay draw is
    byte-identical.
  - `TextInput` - single-line field; tap-to-focus, typed keys edit the text (via `TextEntry`), blinking caret.
    A held key auto-repeats (Backspace deletes / a character keeps typing) at the OS repeat rate. `SetText(value)`
    replaces the buffer programmatically (clamped to `MaxLength`, seen as a change by the next `Update`); `Focus()` /
    `Unfocus()` drive focus directly. The placeholder is `LocalizedText` via `PlaceholderContent`. With a theme, a
    placeholder that is too long for the field ends with dots.
    A release outside unfocuses after applying that frame's committed text, fallback keys, Backspace and paste.
    A frame's edits go to the field focused when the frame began, so a field a tap focuses edits from the next frame
    and one frame's typing never lands in two fields when focus moves between them.
    `PrefixContent` is an optional `LocalizedText` that defaults to empty and resolves lazily through the current localization catalog. It draws in `TextColor` before either the
    placeholder or typed text. It is presentation only, so editing and `MaxLength` apply solely to the text
    buffer. `Opacity` fades the whole field for a host transition, and `TextScale` (default `1f`) scales the prefix,
    text and placeholder only (the rect, the caret sliver and the hit-testing are unchanged). All three share the
    field's content inset and overflow clip. The caret sits after the prefix plus typed text, or after the prefix
    alone when the buffer is empty. The scale carries every width term the draw derives, so the overflow clip
    engages where the drawn content actually reaches the border. Content wider than the box is clipped to it
    (caret included) rather than painting over whatever is beside the field, and the clip only engages when the
    content actually overflows, so a field that fits costs no extra flush. `NumberField` clips the same way.
    Neither scrolls the visible window with the caret yet.
  - `TextArea` - multi-line field for long free text, constructed with the `ITextMeasurer` its layout uses
    until a `Font` is set. `MaxLength` defaults to `DefaultMaxLength` (4000 UTF-16 units). Tap focuses and places
    the caret, and a release outside unfocuses after applying that frame's edits and caret navigation. As with
    `TextInput`, a frame's edits go to the area focused when the frame began.
    While focused, committed text, Backspace and Ctrl+V or Cmd+V
    paste edit at the caret through `TextEntry`. Enter inserts a newline, while Ctrl+Enter or Cmd+Enter is left
    for the host to read, for example as Send. Delete removes the next scalar. Left and Right step one scalar, Up
    and Down move over visual lines and keep their column across consecutive moves, and Home and End go to the
    ends of the visual line. `SetText(value)` normalises line endings to `'\n'`, drops other control characters,
    replaces lone surrogates with U+FFFD, clamps without splitting a surrogate pair and moves the caret to the
    end. Text greedy word wraps inside an 8 px horizontal and 6 px vertical padding, and long words hard break.
    `ScrollY` (pixels) follows the caret line and the wheel scrolls three lines. The layout is cached until the
    text, inner width, `TextScale` or font changes. A focused frame with no committed text, edit or navigation
    key, paste chord, press or wheel allocates nothing, so held modifiers and function keys cost nothing. `Draw`
    clips to the padded area and draws only the visible lines. Colours, caret blink and the focused hover glow
    match `TextInput`. The placeholder is `LocalizedText` via `PlaceholderContent`. There is no selection.
  - `Tooltip` - auto-sized floating bubble. `ComputeBounds` (flip/clamp) is a pure, testable layout function.
    Opt-in (default off): a two-column title (`Show(title, titleRight, ...)`), a `ShowTitleSeparator` rule under the
    title, a width cap (`MaxWidth` px and/or `MaxWidthFraction` of the viewport) that word-wraps long body lines
    downward instead of overflowing the viewport (hard-breaking a token longer than the cap), and platform-aware
    dismissal via `Dismiss` (`CallerDriven` desktop-hover vs `TapOutside` touch, driven by `Update(Pointer)`) - the
    dismissal policy is a runtime value, not a compile-time platform branch. Each `TooltipLine` carries its own
    `Scale` (default `1f`, a third optional positional field), and `Tooltip.TitleScale` (default `1f`) scales the
    title row, so one shared font can render a size hierarchy (e.g. a bright 1.0 title over 0.84/0.42 body lines).
    Optional rich body lines add a leading `Icon`, a `TitleFont` face and `GapBefore` paragraph spacing.
    `TitleFont` chooses the title face but still uses the body's own `Scale`. `TitleScale` affects only the
    main title row and its right-aligned value. Icons, `Metrics.IconGap` (default `8f`) and `GapBefore`
    are design units independent of text scale. A row is as tall as its text or icon, whichever is taller,
    with both vertically centred. No icon means no inset or icon gap. `GapBefore` also applies to the first
    body line, alongside the existing title gap and between-row line spacing.
    A scaled line still wraps within `MaxWidth`. The text budget subtracts the icon size and icon gap before
    dividing by the line's scale. Continuations keep the hanging text inset, font, scale and colours, with
    the icon and paragraph gap only on the first visual row. A finite cap that leaves no positive text
    budget after an icon inset throws before wrapping. Icon size must be finite and positive, while
    `GapBefore` and `Metrics.IconGap` must be finite and nonnegative.
    The visual descriptors are additive. Existing `TooltipLine` constructors and localized factories keep
    their signatures:

    ```csharp
    public readonly record struct TooltipIcon(Texture2D Texture, Vector4 SourceUV, float Size);
    public readonly record struct TooltipBackdrop(Texture2D Texture, float TileSize, Vector4 Tint);
    ```

    ```csharp
    TooltipLine detail = TooltipLine.Of(localizedText, colour) with
    {
        Icon = new TooltipIcon(iconTexture, new Vector4(0f, 0f, 1f, 1f), 16f),
        TitleFont = true,
        GapBefore = 6f,
    };
    tip.Metrics.IconGap = 8f;
    tip.Backdrop = new TooltipBackdrop(parchmentTexture, 32f, Vector4.One);
    tip.Show(localizedTitle, new[] { detail }, anchor);
    ```

    `Backdrop` defaults to null, preserving the flat `Background` fill and existing tooltip defaults.
    A backdrop replaces that fill inside the existing one-unit border without changing bounds. Its finite
    positive `TileSize` is in design units. The whole texture tiles from the interior's top-left in row-major
    order, and partial edge tiles crop their UVs proportionally. Drawing throws `ArgumentOutOfRangeException`
    before any tile emission if the interior dimensions are nonfinite or the complete grid would exceed
    4096 tiles. This bounds draw work without truncating coverage. The border follows the tiles, then the title,
    optional separator and each body's icon before its text. The caller owns both icon and backdrop texture
    lifetimes. Drawing keeps the caller's sampler and scissor state.
    `TooltipLine.OfSegments` resolves `LabelSegment`s into one body line and keeps each segment's colour
    through word wrapping and hard breaks. Its fallback colour applies when a segment has none.
    `TooltipLine.OfMarkup` is the localized one-template alternative. It resolves `MarkupText` through an
    `InlineTextStyles` map and keeps the resulting colours through the same wrapping path.
    `Opacity` (default `1f`) fades the whole bubble for a host transition, and covers every colour it paints
    (flat or tiled background, border, title row, separator, icons and each body line), so `0` is fully
    transparent. RGB and source run colours stay unchanged.
    `AnchorMode` (default `TooltipAnchorMode.Centered`, the bubble straddling the anchor) switches to
    `Offset` for cursor-style placement: the bubble's left edge sits at `anchor.X + Metrics.AnchorOffsetX`,
    so it lands beside a pointer instead of under it (a negative offset places it to the left). The vertical
    rule and the viewport clamp are shared by both modes.
    `TooltipStackLayout.Place` arranges several measured bubbles beside one pointer, flipping the whole group
    at viewport edges. Use `AnchorFor` with each result and the same `TooltipMetrics` to show offset-mode
    tooltips in their assigned boxes. Keep the total group within the viewport.
  - `ContextMenu` (18.2.0) - a right-click option menu anchored at a screen point: a title band over a stack of
    selectable rows, the OSRS-style option list. `Open(title, entries, screenPoint)` shows it (reopening while
    open just replaces the content and the anchor), `Update(Pointer)` drives one frame, and `Draw(batch, white)`
    paints it. Entries accept caller-ordered `LabelSegment` values through
    `ContextMenuEntry.Segmented(...)`, so separately localized verb and target text can use independent colors
    without splitting translated strings. Legacy text resolves once: the title in `Open`, each row through
    `ContextMenuEntry.Of(label, rightDetail, ...)` at construction (the `TooltipLine.Of` precedent), so the draw
    path never re-resolves and a runtime locale switch means rebuilding legacy entries. Segments carry
    `LocalizedText` and resolve during layout and draw. A row carries an optional
    right-aligned `RightDetail`, per-row `LabelColor` / `DetailColor` overrides, an opaque `long Tag` that rides
    through selection, and an `Enabled` flag (a disabled row draws at `DisabledColor`, whatever the caller
    tinted it, and refuses both hover and selection). Results are one-frame flags in the `Dropdown.WasChanged`
    mould, all cleared at the top of the next `Update`: `WasSelected` (also `Update`'s return value) with
    `SelectedTag` / `SelectedIndex`, and `WasDismissed` with `DismissPress`, the position the dismissing gesture
    RELEASED at (null for a menu-cancel), which is what a caller reopening on the dismissing gesture anchors the
    next menu at. The pointer dismissal is a LEFT release outside the menu and nothing else, so a right press
    outside an open menu does nothing to it and a caller wanting right-click-to-reopen watches
    `Pointer.IsRightTapIn` itself and calls `Open` again at the new point.
    `Update(InputManager, PlayerIndex? = null)` layers menu-cancel (Escape / gamepad B / Back)
    dismissal on top, and cancel is live from the first focused frame. `ComputeBounds` / `RowBounds` are pure layout over
    `ITextMeasurer`: the menu's top-left sits at the point and opens down-right, flips to put its BOTTOM at the
    point when the bottom would overflow, and the viewport clamp runs LAST and wins over the flip, so a point too
    close to an edge yields a menu pinned inside the `ContextMenuMetrics.Margin` box that may cover the point
    rather than sit at it. A menu too big for that box pins to the left and top margins and overflows the right
    and bottom edges. An open menu reserves its bounds through `Pointer.BlockRegion` (the `Dropdown`
    precedent) so the world beneath cannot be clicked through it, and the gesture that OPENED the menu can
    neither dismiss it nor select a row in it. Call `Open` before `Update` in the opening frame. If a caller
    updates first, opening-frame protection applies to the next update instead. Assign `Viewport` (the design size) before updating or drawing:
    `Draw` throws while it is `Vector2.Zero` rather than silently pinning the menu into the corner, and throws
    too on a menu built through the measure-only `ContextMenu(ITextMeasurer, ITextMeasurer)` constructor, which
    exists so a headless test can drive the whole interaction with no GPU device and no baked font. `Bounds` and
    `EntryBounds(index)` expose the same live geometry used for hit-testing and drawing. Invalid entry indices,
    null entry collections and null constructor fonts throw an argument exception. A default
    `ContextMenuEntry` and a default `TooltipLine` lay out as empty text. Both `ContextMenu` constructors reject
    null fonts. Code that deliberately passes a null literal to test one overload must cast it to `SpriteFont`
    or `ITextMeasurer`, because those source-compatible overloads otherwise make the literal ambiguous.
    Menu-cancel input is ignored while `InputState.WindowFocused` is false.
  - `PanelFrame` + `PanelFrameMetrics` + `WindowDrag` - a NON-MODAL titled window frame, as pure statics rather
    than a retained widget. Reach for it instead of `PopupPanel` whenever the world underneath must stay visible
    and live: a side panel, a bank window, an inventory window. `PopupPanel` is modal, and reserves the whole
    scrim rect on the pointer.
    `Inner`, `StripRect`, `TitleRect`, `CloseRect`, `ContentRect` and `FooterRect` are the bands, each derived
    from the one above it with no gap and no overlap, and an absent band (no tab strip, no footer) collapses to
    zero height rather than leaving a hole. `TitleTextOrigin` centres a measured title in its row.
    `DrawFrame` / `DrawTitle` / `DrawClose` walk exactly those functions, so the rect a click-through guard
    tests and the rect the player sees cannot drift. The title and the optional right-aligned readout are
    `LocalizedText` (build a readout with numbers in it through `LocalizedText.Of(id, args)`).
    Sizes travel in a caller-supplied `PanelFrameMetrics` (frame thickness, bevel, title height, close size,
    text pad) rather than in `GuiTheme` or in baked constants, because a size is a per-widget decision while a
    palette is global. `PanelFrameMetrics.Default` is the shipped shape (6 / 2 / 26 / 20 / 8). Colours come from
    `GuiTheme`: the four this needs (`BorderShadow`, `TitleFill`, `TabFill`, `TabActiveFill`) derive from the
    palette already set, so an existing theme needs no edit.
    It reserves NOTHING on the `Pointer`. Which taps a window swallows is the window's call: a caller that wants
    the world ignored under its panel calls `Pointer.BlockRegion` with its OWN bounds, and one that wants a
    click-through stripe leaves it alone. Blocking here would make every consumer modal over its own rect.
    That is the container default here (`Panel.BlocksPointer` and `ScrollablePanel.BlocksPointer` are opt-in
    too), and a window that forgets the call gets world clicks through it with nothing to catch that.
    `WindowDrag` is the title-bar drag. It stores an OFFSET from wherever the window's own layout put it, so a
    window keeps its placement rule across a resize. `Update(pointer, grip)` latches the grab once on the press
    frame (`Pointer.IsPressOriginFresh` and `Pointer.IsDragStartIn(grip)`, so an occluded press origin never
    latches) and holds it until the button goes up, wherever the cursor wanders,
    because re-reading the press origin every frame drops the grab as soon as the grip travels further than the
    title row is tall. A held drag calls `Pointer.ConsumeGesture`, so a release over the world is not a world
    click. `Place(natural, viewport)` clamps the window inside the viewport and writes the clamp BACK, so
    dragging off the edge banks no distance the window did not travel. `Release()` lets go without forgetting
    the position (for a close under a held button), `Reset()` forgets it.
    The game keeps: the palette values, the metric numbers, which taps it swallows, each window's natural-bounds
    rule, and the grip rect (normally `TitleRect` less `CloseRect`, so a press on the cross only ever closes).

    ```csharp
    // Layout: where this window wants to be, then where the player has dragged it to.
    Rect natural = Layout.Resolve(viewport.DesignBounds, Anchor.Center, 320f, 240f, 0f, 0f);
    Rect bounds = _drag.Place(natural, new Vector2(viewport.Width, viewport.Height));

    // Input: the grip is the title row less the close square, so the cross is never also a grab.
    PanelFrameMetrics? frame = theme?.Frame();
    Rect title = PanelFrame.TitleRect(bounds, stripHeight: 0f, metrics: frame);
    Rect close = PanelFrame.CloseRect(bounds, stripHeight: 0f, metrics: frame);
    var grip = new Rect(title.X, title.Y, close.X - title.X, title.Height);
    _drag.Update(pointer, grip);
    if (pointer.IsTapIn(close)) Close();
    pointer.BlockRegion(bounds);   // this window's call, not the frame's

    // Draw: no scrim, so the world stays visible behind it.
    PanelFrame.DrawFrame(batch, white, bounds, metrics: frame);
    PanelFrame.DrawTitle(batch, font, white, bounds, stripHeight: 0f, title: BankStrings.Title,
        readout: LocalizedText.Of(BankStrings.Used, used, capacity), showClose: true,
        closeHovered: pointer.IsPointerIn(close), metrics: frame);
    DrawRows(batch, PanelFrame.ContentRect(bounds, stripHeight: 0f, metrics: frame));
    ```
  - `HudLayout` + `HudLayoutEditor` - saved HUD centers and an isolated edit draft. `HudLayoutPosition` stores
    normalized center coordinates as serializable properties. `HudLayout.Resolve` combines a saved position
    with the caller's current size and clamps the complete rectangle without rewriting the saved value.
    `HudLayoutEditor.Begin` copies valid positions, `Update` captures one topmost region through `Pointer`,
    `Reset` removes supplied overrides from the draft, `Commit` returns a copied dictionary, and `Cancel`
    discards it. The caller supplies regions in draw order, including hidden ones it wants to show as ghosts,
    and owns their drawing, localized labels, modal keyboard behavior and settings persistence. See
    [Saved HUD layout](../docs/USING-KHAOZENGINE.md#saved-hud-layout).
  - `WindowStack` (since 21.3.0) - the z-order of overlapping non-modal windows. It raises a window on open and
    on press, updates open windows top to bottom with every window above occluded on the `Pointer`, and draws
    them bottom to top. Update it before any layer beneath reads the pointer, and draw tooltips and menus after
    its `Draw`. See
    [Overlapping windows](../docs/USING-KHAOZENGINE.md#overlapping-windows-windowstack-2130).
    - `Add(window, band)`, `Remove`, `BringToFront` and `Order` manage registration and order.
    - `Update(pointer, input, dt, receivesInput)` updates the windows and leaves their areas occluded and
      reserved with `BlockRegion` for the layers beneath.
    - `Draw(batch, pointer)` occludes the open windows above each window, mirrors the last update's capture
      and no-input modes, and clears occlusion at the end.
    - `Covers(point)` reports whether an open window lies under a point.
    - `CloseFront()` closes the top-most open window that closes on Escape.
    - `IsCapturing` is true when the last `Update` ran in capture mode. Gate a global Escape on it, because a
      capturing window's own popup handles Escape that frame.
    - `WindowBand` is `Docked`, `Floating` or `Topmost`, bottom to top. No window rises above a higher band.
    - `IStackWindow` is the window contract: `IsOpen`, `Bounds`, `CapturesPointer`, `ClosesOnEscape`,
      `Contains`, `Occlude`, `Close`, `Update` and `Draw`.
    - `WindowUpdate` carries `Pointer`, `Input`, `Dt`, `ReceivesInput` and `IsFront` to one window's update.
    - `SlotGrid`, `GuiDragContext.OfferTargetIn`, `TreeView`, `ScrollablePanel` drag edge scroll,
      `PropertyGrid`, `GuiSurface.HoverCaptured` and `PointerCaptured`, `ScreenStack.PressBeganOverUi`,
      `PannableCanvas.TryGetTap`, `DraggableBottomSheet` and `SnapStrip` honour occlusion.
  - `PopupPanel` - modal dialog: scrim + title + `PopupRow` content + dismiss/primary footer. `Update` reserves
    the whole `ScrimRect` (the full viewport the scrim dims) through `Pointer.BlockRegion`, not just the panel,
    so a click on the dimmed area cannot reach the UI underneath. That only matters when the popup is driven
    directly in immediate mode: hosting it in a non-passthrough `Screen` already blocks everything below.
    Text is `LocalizedText`: `TitleContent` / `DismissContent` / `PrimaryActionContent` and the resolve-at-build
    `PopupRow.Header(LocalizedText)` / `Stat(LocalizedText, LocalizedText, ...)` factories (rebuild the rows to pick
    up a runtime locale switch). Overflowing content
    scrolls (wheel via the `Update(Pointer, float wheelDelta)` overload + drag-to-scroll, scissor-clipped, `ScrollOffset`
    read-only, `ScrollWheelSpeed` tunable); the two footer buttons shrink to fit a narrow panel (wide panels stay at the
    fixed width). Opt-in additive: `WrapLongLabels` wraps a stat row with an empty value across the content width (row
    grows to fit); `PopupRow.Stat(..., iconColor)` draws a small colour swatch before the label; `Opacity` fades the
    whole popup for a host transition. Defaults keep every existing consumer byte-identical.
    **N-button footer** (`SetFooterButtons(IReadOnlyList<PopupAction>)`): an additive alternative to the classic
    dismiss/primary pair. A `PopupAction` is a `LocalizedText` label, an optional `Action` callback, and an
    `Enabled` flag. A non-empty `FooterButtons` list REPLACES the dismiss/primary footer entirely and lays the
    buttons out right-to-left, with index 0 the rightmost slot and the default action (the one Enter fires,
    rendered in the primary green). `CancelIndex` (default -1, resolving to the last footer action) names which
    one Esc fires. `HandleKeys(InputState)` is the additive keyboard entry point a host calls alongside the
    existing pointer-only `Update` overloads to wire Enter/Esc without hand-rolling the key checks itself. A
    footer callback is safe to mutate the list mid-fire (for example closing the dialog from inside the very
    action it just ran). An empty `FooterButtons` list leaves the classic dismiss/primary footer completely
    unchanged, so every existing consumer stays byte-identical.
  - `SnapStrip` - caller-drawn horizontal fixed-pitch strip, with anchored snapping and no built-in wheel
    policy. Its `BlocksPointer` defaults to true and reserves after admission. Reservation leaves taps
    available to caller-owned items. Committed drags consume even with reservation disabled. Update every
    open frame, clip the returned partial visible items, and draw tooltips after restoring the clip.
  - `ScrollablePanel` - wheel/drag scrolling fixed-height list. Set `DragScrollingEnabled = false` when row
    content owns pointer dragging and the wheel must remain available. It defaults to true. Rows are drawn
    between `BeginClip`/`EndClip` (scissor), and hit-tested with `TappedItemIndex`. Opt-in overlay chrome (all default to no-ops, so existing callers are
    byte-identical): a header band (`HeaderHeight` + `DrawHeader`, whose title is a `LocalizedText`) above the
    scroll region; a slide-up animation
    driven by an external `TransitionAlpha` from a docked bottom edge (`SlideFromBottom`); drag-to-resize the header
    within `MinHeight`/`MaxHeight` (`Resizable`); and a dimmed `Scrim` with tap-outside-to-close (`ScrimDismissed`).
    Geometry is exposed via `CurrentBounds`/`ContentBounds` (== `Bounds` with no knob set). Opt-in height glide
    (10.121.0, `HeightGlideSeconds`, default 0 = off): when the caller-owned `Bounds` height changes while the
    panel is visible (e.g. a content-driven height recompute after ItemCount changes), `EffectiveHeight` eases
    toward the new target over that many seconds instead of snapping, via the new dt-fed
    `Update(Pointer, InputState, float dt)` overload (the legacy no-dt `Update(Pointer, InputState)` overload never
    glides). It always snaps on the first update and whenever the panel is fully hidden
    (`TransitionAlpha <= 0`), and never fights an active drag-resize.
    Opt-in drag-edge scrolling (`DragEdgeScrollingEnabled`, default false) lets a live `GuiDragContext` move a
    long list through the `Update(pointer, input, dt, dragContext)` overload. The top and bottom bands come from
    `ContentBounds`, so the header never scrolls. Speed grows linearly with edge penetration up to
    `DragEdgeScrollSpeed`, uses `dt`, and clamps at both scroll limits. `DragEdgeScrollBand` defaults to 40 design
    pixels and is clamped so the bands cannot overlap. An inactive drag, hidden panel or list without overflow is
    a no-op.
  - `TreeView` - scrollable outline over `TreeNode` roots (a `LocalizedText` label, children, an `Expanded`
    flag, a caller-owned `Tag`). `VisibleRows()` is the depth-first walk skipping collapsed subtrees, rebuilt into
    a shared cached list on every call - materialize the result (`ToArray`/`ToList`) before the next call if you
    need to keep it. A tap in a row's caret zone (the `Indent`-wide band at its depth) toggles expansion for a
    node with children, a tap elsewhere in the row selects it (`Selected`, `OnSelected`). The wheel scrolls
    clamped to the content, continuous (`ScrollDelta * WheelSpeed` pixels, no per-notch rounding, the
    `ScrollablePanel.WheelSpeed` idiom) - `WheelSpeed` is `RowHeight * WheelRowsPerNotch` (default 3 rows per
    wheel unit) - and rows are scissor-clipped to `Bounds`. `Update(Pointer pointer, in InputState input)`
    accepts a pointer already updated from that snapshot. `Update(InputManager)` forwards through the same
    tap, wheel and reorder logic, preserving the manager's pointer-input suppression.
    Optional `DrawRow`, an `Action<SpriteBatch, Rect, TreeNode, bool>`, replaces the default localized label.
    Its arguments are the batch, visible content bounds, node and selected state. Content starts after the
    depth indent, caret column and padding, clipped to `Bounds`. Fully hidden rows or content are skipped.
    The callback runs inside a content scissor, preserving any outer clip, while the tree keeps painting
    carets, selection fills and the reorder indicator. Custom painters own localization, text scale and
    opacity. Set `DrawRow` to null to restore the default label path.
    A held press that clears `DragThreshold` (default 6
    pixels) becomes a same-parent drag-and-drop row reorder instead of a tap: a valid drop fires
    `OnReordered(node, oldIndex, newIndex)` and `WasReordered` goes true, an insertion line marks the live target,
    Escape aborts with no drop, and a cross-parent or off-tree release is rejected. The widget only reports the
    move, never mutating `Roots`/`Children` itself, so the host applies it and rebuilds the tree. The wheel scrolls
    even while a drag is armed: the drop geometry (`RowAt`/`RowBounds`) reads the live `ScrollOffset`, recomputed
    the same frame right after the wheel updates it, so a long list can scroll mid-reorder instead of freezing.
    Setting `CanReorder` (a `Func<TreeNode, bool>?`, default null) gates which rows may drag, consulted on the
    press-origin row before arming: a rejected row never grabs, shows no insertion line, and fires no `OnReordered`,
    while null leaves every row reorderable.
    `ScrollTo(TreeNode)` brings a node into view: expands every collapsed ancestor so it
    rejoins the visible walk, then scrolls the minimal amount needed so its row sits fully inside `Bounds`
    (clamped to `[0, maxScroll]`, the same clamp idiom as `ScrollablePanel.ScrollTo(float)`), a no-op when
    the node is unreachable from `Roots`. `FindByTag(Func<object?, bool>)` walks `Roots` depth-first
    (regardless of `Expanded`, a collapsed subtree is still searched) and returns the first node whose `Tag`
    satisfies the predicate, or null - a host resolves a caller-owned identity (an outline reference) back
    to the live node after `Roots` is rebuilt from fresh data, then calls `ScrollTo` on the result, the pair
    a selection-sync host uses after every rebuild so the highlighted row survives instead of orphaning. The
    selected-row fill now draws via `GuiDraw.FillStyled` against `Style` (a `GuiStyle`, default
    `GuiStyle.Default`) instead of a flat `GuiDraw.Fill`, so a tree using `GuiStyle.Modern` gets the same
    rounded selection highlight as its other styled widgets. `TextScale` (default `1f`) scales the node labels
    only, so a dense tree fits more text per row without changing `RowHeight`, `Indent` or any hit-testing.
  - `PropertyGrid` - a vertical stack of `PropertyRow`s split label/editor at `LabelFraction`, scrolling like
    `ScrollablePanel` (wheel + scissor clip). Built-in rows: `FloatRow` (a `NumberField`), `BoolRow` (a
    `Toggle`), `TextRow` (a `TextInput`), `ChoiceRow` (a `Dropdown` over either raw strings or localized
    `ChoiceOption` display content with a separate stable string value), `ReadOnlyRow` (a polled display string,
    no input).
    Each row polls its getter every `Update` unless the user is mid-edit/scrub/focus on that row's child widget
    (a `ChoiceRow` polls only while its list is closed, so an in-progress pick is never stomped), so external
    changes (undo, another editor) stay in sync without a change-event bus. A `ChoiceRow`'s setter fires only on
    a real change, so re-picking the already-selected option closes the list without writing.
    `PropertyGrid.HasActiveEditor` ORs each row's own `PropertyRow.HasActiveEditor` (`false` on the base
    `PropertyRow`, `FloatRow` while its `NumberField` is `IsEditing`/`IsScrubbing`, `TextRow` while its
    `TextInput.IsFocused`, `ChoiceRow` while its `Dropdown.IsOpen`), an allocation-free aggregate a host walks
    once per frame to gate a global keyboard chord or hotkey on any row's in-progress edit generically, instead
    of naming one specific row (`KhaozEngine.MapEditor`'s shortcut handler is the reference consumer). The grid draws in
    two passes (every row's label+editor, then a late overlay pass), so a `ChoiceRow`'s open option list draws
    ABOVE the rows below the selector rather than being overpainted by them; the list still draws inside the
    grid's own scissor, so it clips at the grid bounds. A host that needs the list to spill past the grid calls
    `Dropdown.DrawOverlay` itself after the grid's `Draw`. Row labels and a
    `ReadOnlyRow`'s display string truncate to their column via `GuiDraw.TruncateWithEllipsis` (the longest
    prefix that fits plus three ASCII dots, never the single-glyph ellipsis, which may not be baked into a font
    atlas) instead of running under the neighbouring cell or getting hard-cut by the scissor mid-glyph. A row
    fully scrolled out of view is skipped entirely, so it neither hit-tests nor reserves off-view input. A row
    only PARTIALLY visible (its cell straddles `Bounds`' top or bottom edge) still runs, but the cell handed to
    its `Update` is clamped to `Bounds` first, so a sliver a Draw-time scissor already clips cannot still claim a
    tap or drag beyond it. `Draw` is unaffected, it re-sets the row's widget bounds from the full (unclamped)
    `RowEditorBounds` right before drawing. Wheel scrolling is continuous (`ScrollDelta * WheelSpeed` pixels, no
    per-notch rounding, the `ScrollablePanel.WheelSpeed` idiom) - `WheelSpeed` is `(average row height) *
    WheelRowsPerNotch` (default 3 rows per wheel unit, matching `TreeView`'s knob for the same side-by-side feel).
    A row that ran last frame but is culled this frame (scrolled out of view) is
    `Deactivate()`d exactly once as it leaves: the base `PropertyRow.Deactivate()` is a no-op, but `FloatRow`
    cancels its `NumberField` edit, `TextRow` unfocuses its `TextInput`, and `ChoiceRow` closes its `Dropdown`,
    so a focused, mid-edit, or open-list row cannot keep consuming input the grid no longer routes to it.
    `FloatRow.GestureEnded` (a direct pass-through of `NumberField.GestureEnded`) fires once a scrub or typed-edit
    commit on its field finishes, so a host can seal an undo gesture at that boundary - `MapEditorScene` wires
    every terrain/transform/scatter `FloatRow` it builds to `EditorDocument.SealGesture` through this hook, so
    scrubbing one field then another produces two undo steps instead of coalescing into one through the underlying
    command's same-gesture merge.
    Each `PropertyRow` carries an optional `Description` (`LocalizedText?`, null means no tooltip), and
    `PropertyGrid` tracks the row under the pointer during `Update` as `HoveredRow` (`PropertyRow?`, null
    when the pointer is over no row or in the gap between rows) plus a public `RowLabelBounds(int)` (was
    private) returning that row's label rect. A host draws its own `Tooltip` after the grid's `Draw`
    (escaping the grid's scissor, the same pattern `PatchNotesView` and `Room2DGui` use), anchored to
    `RowLabelBounds` of `HoveredRow`'s index, showing `HoveredRow.Description` immediately on hover with no
    delay infra. `HeaderRow` is a `PropertyRow` with no getter/setter and `SpansFullWidth` true: a
    full-width label band with a distinct background fill and a 24f row height (vs the default 28f), used
    to break a long inspector into named sections ("Water", "Noise", "Identity", "Transform", ...) - the
    grid skips the label/editor split for any row whose `SpansFullWidth` is true, so `HeaderRow` needs no
    special-casing in the grid beyond that flag. `PropertyGrid.EditorStyle` (`GuiStyle`, default
    `GuiStyle.Default`) is pushed into every row's inner widget (`NumberField`/`Toggle`/`TextInput`/
    `Dropdown`) as rows are added and whenever it is reassigned, so switching a grid to `GuiStyle.Modern`
    restyles every row's editor in one assignment. `ReadOnlyRow` and `HeaderRow` have no inner widget and
    ignore it. `HeaderBandColor` (default `GuiTheme.Default.Surface`) is the header row's fill, drawn via
    `GuiDraw.FillStyled` against `EditorStyle` so it picks up `GuiStyle.Modern`'s rounded corners.
- `UpdateOverlayView` / `UpdateOverlayScreen` (+ `UpdateOverlayTheme`) - the in-game auto-updater popup, a pure
  presenter over `KhaozEngine.Updates`' `IUpdateStatus`: it announces an available update, shows download
  progress, and shows a dismissible, non-modal `Untrusted` panel when the client cannot authenticate the feed.
  progress, and prompts the restart-and-apply, driven by the theme's trigger key/button (default U / gamepad Y).
  Its dim scrim (like any opaque `Screen.BackgroundColor` via `Screen.DrawBackground`) fills the viewport's
  `WindowBounds`, so under a letterbox scale it covers the whole window instead of leaving the bars showing the
  screen below (10.38.0).
  `UpdateOverlayTheme` injects the palette, layout, trigger binding, and the per-state title/body text. The
  default `TitleFor`/`BodyFor` are **localization-aware**: each line resolves through the ambient
  `LocalizationContext.Catalog` (`KhaozEngine.App`) against the engine-owned `UpdateOverlayStrings` keys
  (`update.overlay.*`, one title + body per `UpdateState`), falling back to built-in English
  (`UpdateOverlayStrings.EnglishDefaults`) when no catalog is wired or a key is absent, so a game localizes the
  overlay just by adding those keys to its catalog with no subclass, and an unlocalized build renders exactly as
  before. A **required** update (`IUpdateStatus.IsRequired`, from the signed manifest) draws its titles through
  the `TitleFor(UpdateState, IUpdateStatus)` overload and swaps in the `update.overlay.*.required` keys, which
  convey mandatoriness and drop the keypress prompt (the client auto-advances via
  `UpdateOverlayActions.AutoAdvanceRequired`); a theme overriding `TitleFor`/`BodyFor` adds its own `IsRequired`
  branch. Overriding `TitleFor`/`BodyFor` still fully replaces the text.
  A second bound key (`Theme.DismissKey`, default `Escape`, plus `DismissButton` / `DismissKeyLabel`) **dismisses**
  the panel for a state the player may decline (`UpdateOverlayView.IsDismissible`: `UpdateAvailable`,
  `ReadyToApply`, `Failed`, never the in-flight `Downloading`/`Applying` and never a required update), which is
  the way out of a repeatedly failing apply. The dismissal is remembered per state, so a recheck landing back on
  the same offer stays hidden and the panel returns only at a state that was not declined.
  `View.ResetDismissed()` clears it, and the theme draws a third `HintFor` line advertising the key
  (`update.overlay.dismiss.hint`). `theme.ToUpdaterUiOptions(...)`
  (`UpdaterUiThemeExtensions`) derives the shim's native progress-window palette (`UpdaterUiOptions`, in
  `KhaozEngine.Updates`) from the same theme (accent from `ProgressFill`, background from `PanelFill`, text from
  `BodyText`), so the in-game overlay and the apply window share one palette. See `docs/UPDATER.md` for the key
  table.
- **Patch notes (`PatchNotesLoader`/`PatchNotesParser`/`PatchNotesDocument` + `PatchNotesView`/`PatchNotesScreen`/
  `PatchNotesTheme`/`PatchNotesStrings`).** Renders a game's player-facing `docs/PLAY_CHANGELOG.md` in-game, in
  the shared changelog style (`docs/CHANGELOG-STYLE.md`): `---`-separated dated builds grouped under
  New/Major/Minor/Rebalance/Bug, with backtick-wrapped upgrade/entity/item names. `PatchNotesParser.Parse(text)`
  turns the markdown into an immutable `PatchNotesDocument` (`Builds` of `PatchNotesBuild`, each a
  `PatchNoteGroup` list of category-labelled `PatchNote`s decomposed into plain/backtick `PatchNoteSpan`s); a bad
  or missing document parses to `PatchNotesDocument.Empty`, never throws. `PatchNotesLoader.Load()` /
  `Load(Assembly, baseDirectory?)` reads `PLAY_CHANGELOG.md` disk-first (next to the running app) then falls
  back to an embedded resource of the same name in the given assembly, mirroring
  `KhaozEngine.Content.ConfigLoader`'s disk-then-embedded convention without a Gui-to-Content dependency; every
  IO attempt is swallowed so a read failure just falls through. `PatchNotesView` is the collapsible, scrollable
  presenter (one build per header, tap to expand/collapse, wheel/drag scroll, `CloseRequested` latches on
  close-tap or Escape). Its per-note word-wrap layout is cached (keyed on content width + the measurer/font
  identity), so `Update`/`Draw`/scrollbar sizing share one computation per note per frame instead of
  re-wrapping a static document's notes on every call - the cache is cleared wholesale whenever the width or
  font changes (e.g. a resize), so it never serves a stale layout. `PatchNotesScreen` is the drop-in modal
  `Screen` wrapper (`SettingsScreen`-style 0.18s
  transitions, always modal) for `ScreenStack` games. `PatchNotesTheme` supplies the palette (panel/header
  fills, text, muted text, code-span accent, and a `CategoryColor(PatchNoteCategory)` per-category badge color -
  Rebalance a warm amber) with a `Default` preset; `PatchNotesStrings` supplies the chrome text (title/close/
  empty-state, per-category labels) as `StringId`s with a built-in English `IStringCatalog` fallback so an
  unlocalized build renders correctly.
- **Connection-outage screen (`ConnectionStatusController`/`ConnectionStatusPolicyOptions` +
  `ConnectionStatusSignals`/`ConnectionStatusView` + `ReconnectScreen`/`ReconnectAction` +
  `ReconnectScreenTheme`/`ReconnectStrings`).** A reusable takeover for a dropped or updating server connection,
  split model/view like `PatchNotesLoader`/`PatchNotesView`. `ConnectionStatusController` is the headless brain:
  feed it a primitive `ConnectionStatusSignals` (`Phase`, `PlannedUpdate`, `EtaUtc`, `Attempt`,
  `SecondsUntilRetry`, an optional message `StringId`) every frame via `Update(signals, dt)`, and it returns a
  `ConnectionStatusView` whose `Mode` is `None`, `Banner` (the consumer draws its own, none ships), or `Screen`.
  A planned update escalates to `Screen` immediately, a generic drop shows `Banner` and escalates only past
  `ConnectionStatusPolicyOptions.EscalateAfterSeconds` (default 6s), and `MinScreenDurationSeconds` (default
  1.5s) holds the screen once shown so a sub-second reflap cannot flicker it away and back. The controller is
  netcode-free, with no dependency on `NetWorld`/`Netcode`/`ServerStatus`. `ReconnectScreen` is the matching
  `Screen` for `ScreenStack`, drawn from only a 1x1 white texture and a `SpriteFont`: a full-window scrim, a
  title chosen by `Kind`, a large m:ss countdown while a future `EtaUtc` holds (clamped at zero back to the
  reconnecting title), attempt/retry lines otherwise, a reassurance line, an asset-free dot-ring spinner, and an
  optional `ReconnectAction` button row. `Create(white, font, viewport, currentView, theme?, actions?)` polls
  `currentView` every frame rather than gating on `Mode`, so the caller controls visibility by push/pop on the
  stack. `ReconnectScreenTheme` (a settable class, `Default` derived from `GuiTheme.Default`) carries the scrim
  colour and alpha, every text and spinner colour, the titles and reassurance as `LocalizedText`, the
  attempt/retry format keys, an optional `DrawBackground` hook, and the button/layout metrics.
  `ReconnectStrings` supplies the engine-owned `reconnect.*` keys with a built-in English fallback.
- `DiagnosticsOverlay` (+ `DiagnosticsOverlayTheme`, `OverlayRow`/`OverlaySection`) - a reusable in-game
  telemetry HUD, a pure presenter modeled on `UpdateOverlayView`. The game assembles sections each frame and
  feeds them via `SetSections`, or registers a provider once with `SetSectionsProvider(provider, refreshInterval)`
  and lets `Update` rebuild them on that interval (a built-in throttle: polls immediately, then every interval
  seconds; interval 0 = every frame; null provider detaches) instead of a hand-rolled per-frame timer around
  `SetSections`; `Update(InputState, dt)` toggles on `Theme.ToggleKey` (default F1; optional
  gamepad button) and fades (headless-testable, `InputState.Empty` inert); `Draw` renders a corner panel
  (`Theme.Corner`) of titles + right-aligned values. `PerformanceSection(FrameStats)` /
  `PassTimingsSection(PassTimings)` / `NetworkSection(in ClientNetStats)` /
  `NetworkSection(in NetTransportStats)` populators cover the common cases
  (from `KhaozEngine.Diagnostics`). `DrawStatsSection(in RenderFrameStats)` (the `Primitives` frame counters)
  adds a "Draw stats" section (draw calls, instances, triangles, quads, flushes, texture switches, upload KB).
  `PassTimingsSection` lists one row per pass name (in first-sampled order)
  with that pass's rolling avg/min/max milliseconds - CPU encode time, not true GPU time (see the
  `KhaozEngine.Render3D` README / `docs/USING-KHAOZENGINE.md`).
  Every title and row label supplied by these built-in populators, plus the disconnected Network value, resolves
  through the public `DiagnosticsOverlayStrings` `StringId` fields. The `diagnostics.overlay.performance.*`,
  `diagnostics.overlay.pass-timings.*`, `diagnostics.overlay.draw-stats.*`, and
  `diagnostics.overlay.network.*` keys have built-in English fallbacks that preserve the historical output.
  Dynamic pass names, formatted numbers, and conventional units remain raw tokens. Custom section text stays
  game-owned.
  `Bounds` is the last-drawn panel rect (empty when hidden/faded-out), so a caller can place an `OverlayLegend`
  at `Bounds.Right` + a gap to sit a second panel directly beside it.
- `DiagnosticsHud` - turn-key wiring of the frame-cost HUD: bundles a `FrameStats` meter, an optional
  `PassTimings` meter (3D hosts), and a `DiagnosticsOverlay` behind one object, with a throttled provider that
  assembles the Performance / Draw-stats / Pass-timings / (optional) Network / Build sections. The Build section
  is one row, the app's name as the label and its build version as the value, shown for every game with no
  wiring and no debug switch. By default it is the entry assembly's product name and its
  `AssemblyInformationalVersionAttribute`, with a `+` build metadata suffix (the SourceLink commit) dropped.
  `SetBuildIdentity(string name, string version)` shows the game's own display strings instead, e.g.
  `Diagnostics?.SetBuildIdentity(BuildConfig.Product, BuildConfig.DisplayVersion)`. The identity is read once,
  on the first refresh that shows it, never per frame. Its title uses the already shipped
  `DiagnosticsOverlayStrings.BuildTitle` (`diagnostics.overlay.build.title`, English fallback "Build") alongside
  the other built-in keys. The name and version are shown verbatim as non-localizable tokens. Call
  `Update(input, dt)`
  once per frame (samples FPS, handles the toggle + fade), feed `SetDrawStats(in RenderFrameStats)` the aggregate
  and (3D) sample its `PassTimings`, then `Draw`. Hidden by default, and while hidden the provider builds nothing,
  so the only cost is the surfaces' always-on counter increments. `SetNetStatsSource(Func<ClientNetStats?>?)` opts a
  rich Network section in and out with the active screen. `SetTransportStatsSource(Func<NetTransportStats?>?)` is
  the link-health form for clients that measure ping and loss without rate windows or correction metres. Each
  setter replaces the active network source, and passing null removes it. `AddSection(Func<OverlaySection?>)` is the composition seam
  for a section of the GAME's own: it renders after the built-in ones instead of replacing them, is polled on the
  same throttled refresh, and returning null omits it for that refresh. Registration order is render order, and
  `ClearSections()` drops the added ones. Reaching past this to `Overlay.SetSectionsProvider` installs a provider
  OVER the built-in one and costs all five built-in sections, which is the trap this seam exists to close.
  The ctor's `visibleAtBoot` starts the panel shown (default false), for a build whose tester has to read a value
  without first finding the toggle key. `GameApp`/`GameApp3D` wire one automatically (F1).
- `TextEntry` - headless editing helper used by `TextInput`. On an `AppWindow` it reads the OS committed Unicode
  stream, so layout changes and dead-key commits work. Hand-built snapshots keep the US key-map fallback.
  Ctrl/Super (Cmd) suppresses ordinary shortcut chords, while AltGr text is admitted. Ctrl+V / Cmd+V pastes.
  `InputState.WasTyped` still drives Backspace and fallback character repeat at the OS rate. Keypad
  keys type their digit/dot/operator characters shift-independently in the fallback via the
  `Keypad0`..`Keypad9`/`KeypadDecimal`/`KeypadAdd`/`KeypadSubtract`/`KeypadMultiply`/`KeypadDivide`/`KeypadEqual`
  members on `KhaozEngine.Windowing.Key`. A physical keypad Enter is folded into the regular `Enter` by
  `AppWindow`, so it commits/confirms identically everywhere, with no separate `KeypadEnter` member. The optional
  `filter` is a `Func<string, char, bool>` (buffer accumulated so far THIS call, candidate char) rather than a bare
  `Func<char, bool>`, so a stateful filter (e.g. `NumberField`'s "at most one dot") is validated against every char
  this same call already admitted - a multi-key frame or a paste - instead of a stale pre-call buffer.
- `GuiDraw.TruncateWithEllipsis(text, maxWidth, measureWidth)` - fit a single line of text to a width: returns
  the text unchanged when it fits, otherwise the longest prefix that fits with a trailing `"..."` appended
  (three ASCII dots, binary-searched against the caller-supplied measure function, e.g.
  `s => font.Measure(s).X`, so it is pure and headless-testable). When not even the dots fit, `"..."` is still
  returned. `PropertyGrid` cell/label text and the map editor's status strip draw through it.
- `GuiDraw.Fill(batch, white, rect, color)`, `GuiDraw.Border(batch, white, rect, thickness, color)`,
  `GuiDraw.BorderSingleCoverage(batch, white, rect, thickness, color)` and
  `GuiDraw.Line(batch, white, a, b, thickness, color)` - the 2D primitives, public alongside
  `TruncateWithEllipsis` so a game drawing its own chrome in its own pass calls the engine helper instead of
  hand-building four rects. All four take a 1x1 white texture (Render2D has no primitive renderer). `Fill`
  draws the rect verbatim, `Border` strokes a `thickness`-wide outline just inside it and snaps rect and
  thickness to whole device pixels in a point-space pass (a no-op elsewhere), and `Line` is a single rotated
  quad between two points. Everything else on `GuiDraw` (`FillStyled`, the skin path, the glow, the widget
  geometry helpers) stays internal widget plumbing with no consumer contract.
- `OverlayLegend` (+ `LegendEntry`, `OverlayLegendTheme`) - a domain-agnostic color-swatch + label panel for
  debug overlays: `SetEntries(IReadOnlyList<LegendEntry>)`, `EntryCount`, `Measure(SpriteFont)` -> `Rect` (empty
  when no entries), and two `Draw` overloads - `Draw(SpriteBatch, SpriteFont, Texture2D, Rect viewport)`
  (anchors to `Theme.Corner`/`Theme.Margin`) and `Draw(..., Vector2 topLeft)` (places the panel at an explicit
  top-left, e.g. beside another panel). `Bounds` is the last-drawn panel rect. No `Visible`/fade state of its
  own - the caller only calls `Draw` while its own overlay is on. `Theme` (`OverlayLegendTheme`) injects the
  look + layout (fill, border, label colour, thickness, padding, swatch size/gap, row spacing, text scale,
  anchor); `OverlayLegendTheme.Default` is the neutral grey palette it shipped with, and
  `OverlayLegendTheme.FromDiagnostics(DiagnosticsOverlayTheme)` derives a matching palette so a legend sits
  beside a `DiagnosticsOverlay` in the same style. `LegendEntry(Color Swatch, string Label)` is one row. The
  collision-shape debug overlay (`KhaozEngine.Render3D.Debug.CollisionShapeOverlay`) is the first consumer,
  and it is reusable by any future overlay layer.
- **Toast notifications (`Toast`/`ToastKind` + `ToastStack`/`ToastTheme`/`ToastView`).** A headless, retained
  stack of transient/sticky notification popups (status messages, loot pickups, connection state), drawn
  corner-anchored with tap-to-dismiss. `ToastStack` is the model: `Show(LocalizedText, ToastKind = Standard,
  float? duration = null, string? key = null)` adds a toast (`ToastKind.Standard`/`Warning`/`Danger` pick the
  palette). `duration` `null` defaults to `DefaultDuration` (6s), `<= 0` makes it sticky (`ShowSticky` is the
  shorthand - never expires on its own, only a tap dismisses it, and it draws no countdown timer bar). A
  non-null `key` shared with an already-active toast REPLACES that toast in place, at its current index, with
  fresh state, instead of stacking a new one - the mechanism for a repeated status line ("reconnecting" then
  "reconnected") that stays pinned at one slot without reordering or growing the stack. `Dismiss(Toast)` /
  `Dismiss(int)` remove one toast, `Clear(string key)` removes by key, `ClearAll()` empties the stack.
  `MaxVisible` (default 5) caps how many toasts show at once. Over the cap the oldest NON-STICKY toast is
  evicted first, and only once every remaining toast is sticky does the oldest sticky one get evicted, so a
  flood of transient toasts never buries a sticky warning. `Update(float realDt)` counts down every non-sticky
  toast's `Remaining` and enforces `MaxVisible`. It MUST be fed a raw, unscaled frame delta (`Frame.Dt` /
  `GameClock.RealDeltaSeconds`), never a sim-scaled dt, so toasts keep counting down at real speed while the
  game is paused or slowed. `ToastView` is the corner-anchored layout/input/draw widget: `GetToastBounds(index)`
  is the shared layout both `Update(Pointer)` (tap-dismiss via the press-origin invariant, blocking each
  toast's region for a beneath layer via `Pointer.BlockRegion`, and consuming the gesture on a dismissing tap
  so it can't also fire a widget underneath) and `Draw(SpriteBatch, Texture2D, SpriteFont)` (themed fill/border
  per `ToastKind`, word-wrapped vertically centered text, and a shrinking countdown timer bar on non-sticky
  toasts only) read, so hit-testing and pixels always agree. `ToastTheme` supplies the per-`ToastKind` palette
  (`ToastPalette`: background/border/timer-bar/text) and the layout metrics (`Width`, `MinHeight`, `Gap`,
  padding, `TimerBarHeight`, `BorderThickness`, margins, and the anchor `Corner`, default
  `OverlayCorner.TopRight`). Unlike `GuiTheme.Default`, `ToastTheme.Default` is not a shared, assignable
  instance - it hands back a fresh default `ToastTheme` on every access, so reskinning every toast in a game
  means building one `ToastTheme` instance and passing it into every `ToastView` you construct. See
  `docs/USING-KHAOZENGINE.md` for both hosting patterns (a plain single-`Pointer` host and a permanent
  `ScreenStack` overlay screen).

**Editor inspector widgets (`NumberField` / `TreeView` / `PropertyGrid`).** The three widgets an inspector
panel is built from: a scrubbable/typeable number field, a hierarchy outline, and the grid that hosts typed
rows over get/set delegates (no reflection). `NumberField` also stands alone outside a grid.

```csharp
// A property grid over a selected scene object: label left, typed editor right, split at LabelFraction.
var grid = new PropertyGrid(inspectorRect);
grid.Rows.Add(new FloatRow(Strings.PosX, () => obj.Position.X, v => obj.Position = obj.Position with { X = v },
    dragScale: 0.1f));
grid.Rows.Add(new BoolRow(Strings.Visible, () => obj.Visible, v => obj.Visible = v));
grid.Rows.Add(new ChoiceRow(Strings.Difficulty, new[]
{
    new ChoiceOption(Strings.DifficultyEasy, "easy"),
    new ChoiceOption(Strings.DifficultyHard, "hard"),
}, () => obj.Difficulty, v => obj.Difficulty = v));
grid.Rows.Add(new ReadOnlyRow(Strings.ObjectId, () => obj.Id.ToString()));
grid.Update(input, dt);   // polls getters, runs the focused row's child widget, writes back on a real change
grid.Draw(batch, white, font);

// A scene outline beside it: depth-first rows, caret zone toggles a parent, body tap selects.
var tree = new TreeView(outlineRect);
tree.Roots.Add(sceneRoot);            // TreeNode: label + children + Tag (e.g. the scene object)
tree.OnSelected = node => Select((SceneObject)node.Tag!);
tree.Update(input);
tree.Draw(batch, white, font);

// NumberField also stands alone (drag to scrub, tap to type):
var speed = new NumberField(fieldRect, value: 12f) { Min = 0f, Max = 200f, DragScale = 0.25f, Decimals = 1 };
speed.Update(input, dt);   // InputManager, not Pointer - typing needs the keyboard
speed.Draw(batch, white, font);
```

Panels that already hold a pointer and snapshot can call `tree.Update(pointer, in inputState)`.
Supply a row painter for richer content such as a name, progress bar and right-aligned level:

```csharp
tree.DrawRow = (rowBatch, contentBounds, node, selected) =>
    PaintSkillContent(rowBatch, contentBounds, node, selected);
tree.Update(pointer, in inputState);
tree.Draw(batch, white, font);
```

`contentBounds` excludes the caret and indent and is clipped to the visible portion of the row.
The tree retains its caret, selection fill, scrolling and reorder behavior. The painter owns its
content and localization. Leaving `DrawRow` null keeps the default `LocalizedText` label.

**DPI-aware pixel snapping** (since 10.12.0): when a widget is drawn inside a point-space UI pass (a
`UiViewport` `SpriteBatch.Begin`), the retained widgets and `GuiDraw` snap their rect and border thickness
to whole device pixels, so rounded/box borders render as a uniform 1px on HiDPI and at non-integer window
scales instead of straddling a fractional device-pixel phase (the old "thicker on one side" artifact). The
snapping is a no-op outside a point-space pass, so screen/design/world rendering is byte-identical and a
borderless style stays borderless. Text drawn through the batch in that pass also snaps its origin (the whole
block's ascent baseline, once per `DrawString`, so every glyph of a word stays on one baseline - pair with a
`DpiFont` from `KhaozEngine.Render2D` for a crisp atlas).

`GuiDraw.BorderSingleCoverage(batch, white, bounds, thickness, color)` draws a border with non-overlapping
strips, so translucent corners receive the colour once. It uses the same device-pixel snapping as `GuiDraw.Border`.
The existing `Border` method remains available for callers that need its overlapping corner geometry.

Plain text wrap/alignment lives in `KhaozEngine.Render2D.TextLayout`. Resolved coloured runs use
`ColoredTextLayout.Wrap`. Both operate over the `ITextMeasurer` seam, so the layout math is headless-testable.
Clipping uses `SpriteBatch` scissor (`SetScissor`/`ClearScissor`, DPI-aware, and
nesting: a clipping widget drawn inside another clipping widget is bounded by both). Built on
`KhaozEngine.Windowing` (Pointer/Input) + `KhaozEngine.Render2D` (SpriteBatch/SpriteFont/Texture2D).

## Anchored and safe-area layout

`Layout.Resolve(parent, anchor, width, height, marginX, marginY)` supports nine anchors and stretch.
Apply `SafeAreaInsets` from Primitives to the viewport bounds first to keep UI clear of a notch or
system overlay. The host supplies insets in design units, there is no automatic platform probing.

```csharp
Rect safe = new SafeAreaInsets(top: 24, bottom: 12, left: 0, right: 0).Apply(viewport.DesignBounds);
Rect button = Layout.Resolve(safe, Anchor.BottomRight, 120, 40, 16, 16);
Rect marker = Layout.ResolveFractional(safe, 0.25f, 0.75f, 0, 0);
```

`ResolveFractional` aligns the same fraction of the child with its parent. Fractions are finite values
in [0, 1]. A zero-size child resolves a point. Its optional offsets move the result after anchoring.

## Theme

Attach once during setup. The surface prepares the theme before frame recording. The surface also releases
the theme when it disposes its batch. Dispose the theme earlier to detach it.

```csharp
using KhaozEngine.Gui.Styles;
var library = new ThemeLibrary();
library.Register("game", themeFolder);
var theme = WindowTheme.Attach(surface, library, "game");
theme.PlayerSize = savedUiSize;
theme.ReduceMotion = reduceMotion;
var font = theme.Font("text.label");
// Inside a sprite batch pass
if (!ThemeDraw.Box(batch, bounds, "button", WidgetState.Hover))
    GuiDraw.Fill(batch, whitePixel, bounds, fallbackColor);
```

Use `ThemeLibrary.Plain` for the built-in style. `ThemeDraw.Text` takes `LocalizedText` and
`ThemeDraw.Icon` uses the theme's named icons. `WidgetBlend` lets a game supply its own transition progress.
A custom loop can call `WindowTheme.BeginFrame` before command recording, with its target dimensions, clock
in milliseconds and pass scale. `GameApp` supplies the effective UI scale before `OnUpdate`. A headless
`Render2DSnapshot.Capture` can attach in its setup callback.

An attached theme starts supplying widget metrics and states after its first prepared frame. Dispose
`WindowTheme` between frames. Replace fonts borrowed from the old theme when attaching another theme.
For layout before the first draw, `SlotGrid.Theme` and `ScrollablePanel.Theme` can name the intended
window theme. Subsequent layout follows the last batch that drew the widget.

`WindowTheme.Frame(style)` supplies the window insets, title height, and close-button size for `PanelFrame`.
Use the same metrics for drawing and hit-testing. Scrollable lists reserve room beside their item bounds for the
themed scrollbar. The `list`, `menu`, and `slots` styles own the gaps between rows, menu entries, and cells.
A row or slot style owns spacing inside its part.

`Render2DSurface.CaptureToTexture` and `CaptureToRgba` draw with a separate batch. For a themed capture,
attach and prepare a theme on a headless snapshot target before recording. Widget layout follows that target
until the widget draws in its window again.

Widgets use the pointer state recorded during Update for the current theme frame and the following one, so Update can run before or after BeginFrame.
A size equal to the old default leaves sizing to the theme, except that the grid and list honour explicit assignments of their defaults.

### Key screen widgets

Use the window metrics for its title, hit target and body. Pass the footer height to the footer geometry.

```csharp
var frame = theme.Frame();
Rect close = PanelFrame.CloseRect(window, 0, frame);
Rect body = PanelFrame.BodyRect(window, 0, frame);
Rect footer = PanelFrame.FooterRect(window, frame.FooterHeight, frame);
PanelFrame.DrawFrame(batch, white, window, metrics: frame);
PanelFrame.DrawTitle(batch, font, white, window, 0, Strings.Title, showClose: true, metrics: frame);
ThemeDraw.Box(batch, footer, "window.footer");
```

Use two to six localized options for a segmented choice. Set `TabBarItem.Icon` to a theme icon name to place it
before the caption in themed tabs. A list with a theme reserves the scrollbar
under the same geometry used for rows. Drag its thumb or press the track to page. Set `ListRow.ValueStyleName`
to select the value's text style. It defaults to `text.number`. Keep each `ListRow` instance across frames
so its updated pointer state is available when it draws.

```csharp
var choice = new TabBar([Strings.First, Strings.Second], font, choiceBounds) { StyleName = "segment" };
var list = new ScrollablePanel(listBounds) { Theme = theme, ItemCount = records.Count };
var row = new ListRow { Theme = theme, Bounds = list.ItemBounds(index), Name = Strings.Name,
    Detail = Strings.Detail, Value = Strings.Value, Picture = thumbnail, ControlWidth = 30 };
if (row.Update(pointer)) Select(index);
row.Draw(batch, white, font);
```

Supply a trailing value yourself or let the style's bar.loss duration drive it. A grid can choose a
style per cell and display the remaining cooldown seconds with or without a sweep. Set `GroundStyleName`
to style the background and cell spacing. Counts shrink to fit the cell. Set `AmountStyleName` to draw a
themed badge under the count.

```csharp
bar.LossFraction = previousValue;
bar.FollowLoss = useThemeDuration;
grid.CellStyle = index => CanAfford(index) ? null : "slot.unavailable";
grid.SetContent(index, new SlotContent(icon, Vector4.One, cooldown: .4f) { CooldownSeconds = 2 });
```

A style can opt into movement with `"steps": { "come": 140, "from": [0, 8], "go": 90 }`.
Times are in milliseconds and can refer to named sizes. `come`, `go` and `flare` accept 0 to 1,000.
The ribbon also accepts `stay` from 0 to 60,000 and an optional `flare`. Each `from` coordinate is
a whole theme unit from -1,024 to 1,024. Theme clock values advance one picture for each moving window,
notice, or card. The entrance offset is rounded to whole pixels and the exit fades in place. Keep calling
`ToastView.Draw` while the last notice fades.

`WindowTheme.ReduceMotion` uses a 100 ms fade without displacement or flare. `WindowTheme.SteadyGlow`
holds pulses and animated artwork still while movement continues. Control colours still follow their own timing.
A window can set `IStackWindow.StyleName`
to choose its timing. Set `IStackWindow.DrawsWhileClosing` only when that window can still draw after
it closes. Its input and occlusion end immediately. A sprite that cannot join the moving canvas layer
makes the window settle at once.
Under linear sampling, a moving sprite clamps its outermost half texel inside the canvas layer.

Themed ribbon text looks for `<style>.title` and `<style>.text`, then tries the parent names before falling back to
`text.heading` and `text`. Themed buttons give up side padding down to four units before ellipsizing their labels.
Themed item badges give up edge and badge padding before scaling five-digit counts down to 13 units.
`TextInput` and `TextArea` use the optional `field.hint` ink for placeholders. An explicit placeholder color takes precedence.

Named ribbon text sits in a vertically centered two-line block with a two-unit gap. A picture uses the nearest
`<style>.crest` box and its margins when the theme supplies one. The crest and text move together.
`ToastStack.Show` and `ShowSticky` accept an optional icon name. Themed notices reserve room for a
known icon in the first line and wrap their text beside it. Unthemed notices omit the icon.

A ribbon queues localized messages. Only `Update(realDt)` advances its timing. Pass picture bounds to place artwork independently
of the box inset. Use `ThemeDraw.Label` to draw a caption with the box style's text and ink in the chosen state.

```csharp
ribbon.Show(Strings.Title, Strings.Description, thumbnail);
ribbon.Update(realSeconds);
ribbon.Draw(batch, white, font);
Rect sign = ThemeDraw.Key(batch, position, LocalizedText.Raw("1"));
ThemeDraw.Picture(batch, portraitBounds, "portrait", WidgetState.Selected,
    portrait, new Vector4(0, 0, 1, 1), Color.White, artworkBounds);
ThemeDraw.Label(batch, captionBounds, "portrait", WidgetState.Selected, Strings.Name);
```

A themed title uses the `window.title` gap between the readout and close button. Themed chat puts bare timestamps
in a `chat.time` column and aligns continuation lines under their message. Authors use `text.label` and entries
without an author use `text.quiet`. The history frame uses the chat style's gap between whole rows.
Long author names take a separate line when less than half the row remains, with an ellipsis when needed.
The composer spans the chat width below the history when it fits. Explicit message and timestamp colours override the theme ink.

### Theme files

The built-in `plain` theme is available without a folder. Both of its font names, `plain` and `strong`, use the
engine's embedded default face. A registered theme on disk can extend it by name.

A window theme belongs to one `SpriteBatch`. Frame preparation selects the compact table and applies
the drawing scale immediately. An atlas for a new factor is
prepared from the previously admitted pixels, and the old atlas supplies sampleable pixels until the new one
is ready. Development frames check the registered files at most once per second and install a good replacement
between recordings. A refused replacement leaves the theme running and logs the offending file and field.
Release frames resize from the admitted pixels and skip file polling. Widgets read the theme from their batch.
Retained controls store a transition for each visual part. Input, callbacks, and caller-supplied bounds keep their
existing contracts. When no native theme is active, controls use the regular sprite drawing path.

| Control | Default canvas styles |
|---|---|
| Label, Panel, Button | `text`, `box`, `button` |
| Toggle | `toggle`, `toggle.knob` |
| Slider | `slider`, `slider.fill`, `slider.knob` |
| ProgressBar | `bar`, `bar.fill`, `bar.front`, `bar.mark` |
| TabBar and TabStrip | `tab.strip` with `tab` for fixed tabs or `segment` for an even strip |
| TextInput, TextArea, NumberField | `field`, `field.caret`, and `field.selection` for the number field's initial selection |
| Dropdown | `dropdown`, `menu`, `menu.row`, `scrollbar.knob` |
| GuiSurface | The equivalent panel, label, button and slider styles, with `button.icon` for icon buttons and `badge` for stat chips |
| ScrollablePanel | `list`, `list.group`, `scrollbar`, `scrollbar.knob`, `scrim` |
| ContextMenu, Tooltip, ToastView | `menu`, `menu.row`, `menu.title`, `tooltip`, `tooltip.title`, `tooltip.divider`, `toast` and its severity and timer styles |
| PopupPanel, PanelFrame | `dialog` or `window`, `window.title`, `window.close`, `window.footer`, `scrim` |
| SlotGrid, GuiDragContext | `slots`, `slot`, `slot.empty`, `slot.drop`, `slot.count`, `slot.key`, `slot.cooldown`, `drag` |
| RadialMenu, ChatBox, DraggableBottomSheet | `radial.segment`, `radial.centre`, `chat`, `chat.input`, `sheet`, `sheet.handle` |

When drawing a long list, iterate from `ScrollablePanel.VisibleItems.Start` up to its exclusive `End`.
The range uses the same row metrics as `ItemBounds` and hit-testing. Put row draws between `BeginClip` and
`EndClip` to crop sprite content and theme effects. `WindowStack` closes each window's light layer before
it starts the next window. A radial menu uses its own segment and ring geometry with the theme's fills and ink.
Picture-only radial styles use the artwork's alpha-weighted color on the arc.

A widget can select another style for each exposed part. Default colours come from the theme. Custom text colours
and progress fill tints are applied to the theme's ink and fill respectively. Text fields use the same font for
layout and drawing, including the measured caret and selection. Single-line fields scroll the text to keep the
editing caret visible. Multiline layout follows the last drawing destination. Before its first draw, the widget
uses the font's surface to find the theme.

The dropdown requests the icons `open` and `up`. The window close button requests `close`.
They draw a geometric fallback when a theme omits the icon.

A theme font is a borrowed `SpriteFont` for a text style. Its metrics follow reloads, player size and compact
layout. Measure it before drawing or in Update. The theme factor gives pixels per theme unit. The frame's pass
scale gives pixels per caller unit and defaults to 1. The font reports the native pixel metrics divided by its
pass scale. `GameApp` uses its effective point scale for `Font` measurements. Custom loops supply the
pixels per unit used for layout when they prepare the frame. A drawing scale multiplies the entire layout. The batch applies its viewport, transform and scissor to the resulting text.
`DrawString` and `DrawStringOutlined` accept these fonts in a native canvas pass. `DrawStringRuns` refuses
them because splitting the text at colour boundaries would lose pair kerning. The `text.number` style and its
descendants use equal figures.

A theme file describes colours, sizes, fonts, pictures and styles as JSON. The engine reads it into flat tables that
the drawing uses by index. The reader is internal.

A theme is a folder with a `theme.json`. The program registers each theme with a name and its folder. A name of a theme
has small letters, figures and hyphens. The file has nine parts, and only `format` is always needed:

| Part | Holds |
|---|---|
| `format` | The number `1` |
| `extends` | The name of another registered theme. The entries of this file are laid over the entries of that one, name by name. An entry with the same name replaces the other as a whole, styles included |
| `colors` | Names for colours |
| `sizes` | Names for numbers, and a block `compact` with other values for a small window |
| `fonts` | Names for font files |
| `icons` | One font and a letter for each icon |
| `pictures` | Names for PNG files and how they are cut |
| `texts` | Text styles. `text` must exist after all themes are laid over each other |
| `styles` | Styles. `box` must exist after all themes are laid over each other |

A key that the form does not have is refused, and so is a key that stands twice. Names of entries are words of small
letters, figures and hyphens, joined by points, such as `button.primary`.

### Values

- A colour is `#rrggbb` or `#rrggbbaa`, or `$name` for an entry of `colors`.
- A length is a number in units of a screen of 1920 x 1080, or `$name` for an entry of `sizes`. `line` and `change` also
  take the name of a size. Offsets of a gradient, `opacity`, `grey` and `bright` are plain numbers, and so is everything
  in `pictures`.
- An entry of `colors` or `sizes` may itself be the `$name` of another one.
- `compact` changes only sizes that exist in the ordinary block too.
- Four lengths stand in the order left, top, right, bottom. The four corners of `radius` run from the top left clockwise.

### Files

`"plain": { "file": "fonts/Name-500.ttf" }` names a font, one fixed outline for each file. Every file lies in the folder
of the theme that names it or below it. A path has parts of letters, figures, `-`, `_` and `.`, joined by `/`. No part
starts or ends with a point or has the name of a Windows device such as `con`. A path has at most eight parts.
Capital letters must match the file on every system. No file and no folder on the way may be a link, even one that stays
inside. The folder of the theme itself belongs to the program and may be reached through a link.

`icons` is `{ "font": "signs", "names": { "close": "e001" } }`. A letter is a Unicode scalar in 4 to 6 hex figures. When
themes extend each other, the names are laid over each other and the font of the nearest theme that names one counts.

### Pictures

| Field | Meaning | Default |
|---|---|---|
| `file` | A PNG | needed |
| `density` | Pixels of the file for one unit | 2 |
| `parts` | 1, 3 or 9 | 1 |
| `cut` | The parts that keep their size, counted from the outside of the file | 0 |
| `middle` | `stretch` or `repeat` | `stretch` |
| `over` | The margin of the file that lies outside the box, for a shadow in the picture | 0 |
| `frames` | `count`, `columns` and `per.second` of a picture that moves. The columns and rows divide the picture evenly | none |

Three parts lie side by side when left and right are cut more than top and bottom, and one above the other when it is
the other way round. Equal cuts are refused, because they do not tell the direction. The size of a picture is one frame
without its margin. On a side with a cut the margin is not larger than the cut. A middle that repeats is at least one pixel
of the file in each direction that it repeats.
One-part pictures ignore `cut`. A stretched part uses linear sampling held inside that part. Parts drawn at their
prepared pixel size retain their texels.

### Styles

A style has a `parent`, settings, and a block for each state that it changes: `rest`, `hover`, `pressed`, `selected`,
`selected.hover`, `disabled` and `focus`. A style without a `parent` has `box` as its parent. Settings beside the states
belong to `rest`, so the same setting must not stand in both places.

Layers stand inside a state:

| Layer | Value |
|---|---|
| `shadow`, `inner` | `offset`, `soft`, `spread` and `color`, or a list of two. `color` is needed |
| `fill` | A colour, or `{ "from": "top", "stops": [[0, "#202020"], [1, "#101010"]] }` with rising offsets. `from` is `top`, `left` or `centre` |
| `picture`, `cover`, `light` | The name of a picture, a block, or a list of up to four |
| `border` | `width`, `color`, `sides` as a list of `left`, `top`, `right` and `bottom`, and `outside`. `width` and `color` are needed |

`"none"` takes a layer away. An empty list is refused. A list replaces the list of the parent as a whole.
For shadows and text shadows, `soft` is the CSS blur radius. The Gaussian standard deviation is half that length.
When a layer has two shadows, its first shadow lies on top.

The block of a picture has `name`, `at`, `over`, `move` and `opacity`:

- Without `at` the picture fills the box, and `over` makes it reach over the edges.
- With `at` it stands in its own size at `top.left`, `top`, `top.right`, `left`, `centre`, `right`, `bottom.left`,
  `bottom` or `bottom.right`. Use `move` to shift it, because `over` is not possible then.
- A picture in three parts with `at` as `top`, `bottom`, `left` or `right` runs along that edge. Its parts must lie in the
  direction of the edge, and `over` makes it longer at its two ends only.

The settings are `radius` and `pad` (one length or four), `gap`, `min` (width and height), `text` (a text style), `ink`,
`content` (`tint`, `grey`, `bright` and `opacity` of the icon or picture that the widget draws), `move` (whole units),
`change` (milliseconds into the state), `pulse` and `steps`. Without an `ink` anywhere the colour of the text style counts.

A `pulse` gives `low`, `high` and `time`. It varies the strength of the outer shadows and lights from high to low and
back over one period. A period can use a named size, such as `"$warning.period"`. Set `"none"` to clear an inherited pulse.
The program supplies one clock for all pulses. In steady mode, pulses stay at `high` and animated pictures use their first frame.

A `border` with `sides` stays on these sides and has square corners, also when the style has a `radius`. The radius then
shapes only the fill. Without `sides` the line goes round the box and follows the radius.
An `outside` value on a full border expands the box and its outer corner radii by the same length.

Every layer and every setting falls back on its own: this state, `rest` of the same style, this state of the parent, `rest`
of the parent, and so on up to `box`. `selected.hover` also takes `selected` of each style before its `rest`. `content` and
`border` count as one value each. `focus` is drawn on top of the other state, so its layers never fall back to a `rest`.

A style that sets `fill`, `picture`, `cover` or `light` for `rest` hides the change that a parent makes to the same layer
in another state. In a development build the reader names each such style, layer and state. Name the layer for that state
too, or take it away with `"none"`.

### Changes between states

`change` is the time in which one state turns into another. Colours, borders and shadows change softly. The pictures of a
layer are mixed pair by pair when both states have the same number of them, and each pair has the same size, margin,
`parts`, `frames`, `at`, `over`, `move` and, for multi-part pictures, `cut` and `middle`. When they cannot be mixed, a `picture`
changes at once, and a `cover` or a `light` fades out while that of the new state fades in, also from and to `"none"`.
A changing fill records one box with both paints and the transition share. The canvas mixes gradient stops and
the two paints in premultiplied color, then applies the box and clip coverage once. Borders that change sides
draw both with their respective shares.

The picture atlas is prepared on a worker for the current display factor. The engine opens PNGs through the theme's
file reader, checks their decoded dimensions and resamples in premultiplied colour. Atlas growth adds at most the area that the group needs on a fresh page. The box inside a picture's
margin, the cuts and repeated lengths land on device pixels. Pixel halves round toward the higher pixel.
A group of pictures that can mix shares one texture. If enlargement would exceed the texture side limit, the group
uses the limiting picture's file density for storage and stretches to the display size when drawn.
If a group cannot fit, or a file or texture fails, the currently drawing theme stays active and the refusal names a file.
The program checks file modification time and length for edits, including files from a refused reload. A request
made during preparation replaces any waiting request and starts after the active preparation is consumed.

The canvas draws the shadow, fill and pictures before widget content, then the inner shadow, border, cover and
focus layers. Additive lights draw at the end of their window, including the own light of an inner window. A box
outside a window draws its lights at the end of the box. Window bounds and scroll clips limit lights inside a window.
Its own light can extend beyond the window bounds. A window fade includes these lights when the window and its lights
are recorded together in the same canvas layer. A partial bar cuts only the right edge of the fill and its light.

The preparation worker opens the font files along with the theme. A changed font is detected the same way as a changed
picture. The live theme stays in use if a font cannot open. A factor change or theme reload keeps faces for unchanged
files, so their existing canvas glyph pages can be reused.

### Text styles

An entry of `texts` has `parent`, `font`, `size`, `line` (times the size), `spacing`, `thicken`, `color`, `outline` (`width` and
`color`), `shadow` (`offset`, `soft` up to 8 and `color`), `wrap` (true or false) and `end` (`cut` or `dots`). The entry
`text` must give `font`, `size`, `line` and `color`. `"none"` takes an outline or a shadow of the parent away. Text styles
have no states. Thicken widens each stroke by the given number of units in total and defaults to zero. It leaves
letter advances and line widths unchanged. A text that reacts takes the `ink` of the style that carries it, so a link is a style.

Use a text layout per widget with the internal canvas text drawing. A box label uses its current state's text style and
its blended ink. Text named by a widget uses its own color, with disabled ink in a disabled box. A supplied color takes
precedence. Text drawn in a box follows the box's content offset.

The rectangle specifies left, centre or right and top, middle or bottom. Ascent and descent round to whole layout units.
The CSS line box has 1/64-unit precision. The first baseline is the integer part of half the line height plus half the
difference of ascent and descent. Subsequent lines advance by the line height. The baseline rounds down after the
screen factor is applied. The canvas snaps letters horizontally to quarters of a pixel. Em size caps at 512 device
pixels and stroke growth caps at 16.

A layout measures in units and keeps its broken lines until the text, resolved style, width, line limit, theme table
or factor changes. Measuring and height-limited drawing keep separate results when a shorter layout is needed. A hard line break is retained even with wrapping off. Text is clipped to its rectangle. Dots also
mark omitted text at the line limit or the available height. Outline and shadow scale with the theme factor
and follow the alpha of the text ink. A retained paragraph can mix text styles, colors, icon gaps and picture
gaps. Its lines fit by their actual heights and its text runs share the baseline of their line. A one-piece paragraph uses the label baseline for the same text.

### Icons

The worker also checks that each icon name maps to an outline in the icon font. A one-color icon uses the box's ink
and follows its content tint, greyscale, brightness, opacity and move. The outline is centered in the given square.
Its horizontal origin snaps to the nearest quarter pixel and its baseline to the nearest whole pixel. Its outline
keeps the font's original height and stroke weight.

### Names that a theme does not have

An unknown style looks like its longest known part, so `button.primary.large` looks like `button.primary`, and otherwise
like `box`. An unknown text style ends at `text`. An unknown icon draws nothing. A development build reports each name
once.

### Size of the screen

One unit is the smaller of height / 1080 and width / 1920 in pixels, but never less than 1, times the size that the player
chooses. The sizes in `compact` count when the window has less than 1500 units of width or 900 units of height.

### Refusals and limits

A mistake refuses the whole theme, and the theme that runs stays. The refusal names the theme, the file, the part, the
entry, the state and the field, and for a number what was found and what is allowed.

| Limit | At most |
|---|---:|
| One theme file | 1 MB |
| Depth of the JSON | 16 |
| One name | 64 letters |
| One path | 200 letters |
| Parts of a path | 8 |
| `extends` in a row | 4 |
| Styles and text styles together | 1,000 |
| Parents in a row | 16 |
| Names of colours or sizes in a row | 8 |
| Fonts | 8 |
| One font file | 4 MB |
| Pictures | 500 |
| One picture file | 64 MB |
| One side of a picture | 4,096 pixels |
| All pictures together | 64 million pixels |
| Colours in a gradient | 8 |
| Shadows in a layer | 2 |
| Pictures in a layer | 4 |

The limits count the entries of all themes that are laid over each other. A replaced entry does not count.

These numbers are allowed, the ends included:

| Field | From | To |
|---|---:|---:|
| Entries of `sizes` | -10,000 | 10,000 |
| `radius`, `pad`, `gap` and `min` | 0 | 4,096 |
| `cut` and `over` in `pictures` | 0 | 4,096 |
| `offset`, `spread`, `over` and `move` of a layer, and `move` as a setting | -4,096 | 4,096 |
| `soft`, `width` and `outside` of a layer | 0 | 256 |
| `opacity`, `grey` and the offsets of a gradient | 0 | 1 |
| `bright` | -1 | 1 |
| `change` | 0 | 10,000 |
| `pulse.low` and `pulse.high` | 0 | 1 |
| `pulse.time` in milliseconds | 800 | 10,000 |
| `size` of a text | 1 | 128 |
| `line` of a text | 0.5 | 4 |
| `spacing` of a text | -64 | 64 |
| `thicken` of a text | 0 | 4 |
| `width` of the outline of a text | 0 | 8 |
| `soft` of the shadow of a text | 0 | 8 |
| `density` | 0.25 | 16 |
| `count` and `columns` of `frames` | 1 | 1,024 |
| `per.second` of `frames` | 0.1 | 120 |
