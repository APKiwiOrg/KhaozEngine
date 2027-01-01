using KhaozEngine.Gui.Styles;
using System;
using System.Collections.Generic;
using System.Numerics;
using KhaozEngine.App;
using KhaozEngine.Render2D;
using KhaozEngine.Windowing;
using KhaozEngine.Primitives;

namespace KhaozEngine.Gui
{
    /// <summary>
    /// A tab bar (segmented control) over <see cref="Pointer"/>. By default, N tabs are evenly split within
    /// <see cref="Bounds"/>. Setting positive <see cref="TabWidth"/> and <see cref="TabHeight"/> opts into fixed-size
    /// tabs that wrap through <see cref="Columns"/> with <see cref="Spacing"/>. Clicking an enabled tab makes it
    /// active and raises
    /// <see cref="ChangedThisFrame"/> for that one frame, so the caller swaps the panel body only on an actual
    /// change. The strip draws as a crisp flat segmented control (<see cref="GuiDraw.TabStripDrawGeometry"/>): flat
    /// per-tab fills carry the hover / press / active state, and a SINGLE shared border grid (one outer frame plus
    /// one divider per interior seam, with the active tab's accent outline on top) replaces the old per-tab box, so
    /// no inter-tab seam is doubled and the edges stay uniform and sharp even in a design pass that does no
    /// device-pixel snapping. The active tab uses <see cref="ActiveStyle"/> (the bright-accent
    /// <see cref="GuiStyle.Active"/> look), inactive tabs use the muted <see cref="InactiveStyle"/>
    /// (<see cref="GuiStyle.Secondary"/>). Labels are <see cref="LocalizedText"/> (localized copy or a raw escape
    /// hatch). Call <see cref="Update"/> then <see cref="Draw"/> each frame; <see cref="Update"/> reserves
    /// <see cref="ContentBounds"/> on the pointer (the click-through gate) so a layer beneath can check
    /// <see cref="Pointer.IsBlocked"/>.
    /// </summary>
    public sealed partial class TabBar
    {
        /// <summary>The bar rectangle the tabs are evenly split across; assign per frame from the panel layout.</summary>
        public Rect Bounds;

        /// <summary>The font the tab labels draw with (centred per tab).</summary>
        public SpriteFont? Font;

        /// <summary>The style for the active tab; defaults to the bright-accent <see cref="GuiStyle.Active"/> look.</summary>
        public GuiStyle ActiveStyle = GuiStyle.Active;

        /// <summary>The style for the inactive tabs; defaults to the muted <see cref="GuiStyle.Secondary"/> look.</summary>
        public GuiStyle InactiveStyle = GuiStyle.Secondary;

        /// <summary>
        /// Uniform fade multiplied into every colour's alpha at draw time (1 = opaque). Lets a caller fade the whole
        /// bar in/out with a host transition. Default 1 is a no-op. Mirrors <see cref="PopupPanel.Opacity"/>.
        /// </summary>
        public float Opacity = 1f;

        /// <summary>
        /// Uniform scale for every tab label (each centred within its tab). Defaults to <c>1f</c> (today's
        /// rendering, byte-for-byte). Scales the LABEL text only: the tab bodies, the shared border grid, the
        /// active accent outline, and <see cref="TabRect"/> hit-testing are all unchanged, so a smaller scale
        /// lets long labels fit a narrow bar without shrinking the tabs.
        /// </summary>
        public float TextScale = 1f;

        float _tabWidth;
        float _tabHeight;
        float? _spacing;
        int _columns;

        /// <summary>Fixed tab width. Zero keeps the even-split layout. Both width and height must be positive to opt in.</summary>
        public float TabWidth
        {
            get => _tabWidth;
            set => _tabWidth = float.IsFinite(value) && value >= 0f
                ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>Fixed tab height. Zero keeps the even-split layout. Both width and height must be positive to opt in.</summary>
        public float TabHeight
        {
            get => _tabHeight;
            set => _tabHeight = float.IsFinite(value) && value >= 0f
                ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>Tabs per row in fixed-size layout. Zero uses all tabs in one row.</summary>
        public int Columns
        {
            get => _columns;
            set => _columns = value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>Horizontal and vertical gap between fixed-size tabs. Default zero.</summary>
        public float Spacing
        {
            get => _spacing ?? WidgetPaint.Spacing(StripStyleName ?? "tab.strip", Font, _themeBatch);
            set => _spacing = float.IsFinite(value) && value >= 0f
                ? value : throw new ArgumentOutOfRangeException(nameof(value));
        }

        /// <summary>
        /// Where the wrapped BLOCK of fixed-size tabs sits horizontally inside <see cref="Bounds"/>. Defaults to
        /// <see cref="GuiAlign.Left"/>, which anchors it at <c>Bounds.X</c>, so an existing bar is unmoved.
        /// <see cref="GuiAlign.Center"/> is what a side panel wants: two rows of five centred in a band wider than
        /// they are, lining up under each other. Applies to the fixed-size layout only, since the even-split
        /// layout fills <see cref="Bounds"/> exactly and has nothing to align. <see cref="ContentBounds"/> follows
        /// it, so the reserved region moves with the tabs rather than staying behind at the left edge.
        /// </summary>
        public GuiAlign BlockAlign = GuiAlign.Left;

        /// <summary>
        /// This bar's fixed-size layout as one value, for the <see cref="TabStrip"/> statics. Hand it to
        /// <see cref="TabStrip.TabRect"/> or <see cref="TabStrip.TabAt"/> to hit-test the same rects this bar
        /// draws from code that holds no widget. Meaningless in the even-split layout, which has no tab size.
        /// </summary>
        /// <returns>The strip shape built from <see cref="TabWidth"/>, <see cref="TabHeight"/>,
        /// <see cref="Spacing"/>, <see cref="Columns"/> and <see cref="BlockAlign"/>.</returns>
        public TabStripMetrics Metrics => new(TabWidth, TabHeight, Spacing, Columns, BlockAlign);

        readonly TabBarItem[] _items;
        readonly LocalizedText[] _labels;
        int _activeIndex;
        int _hoverIndex = -1, _pressIndex = -1;

        /// <summary>The tab labels, in layout order (left to right).</summary>
        public IReadOnlyList<LocalizedText> Labels => _labels;

        /// <summary>The tab descriptors, in layout order.</summary>
        public IReadOnlyList<TabBarItem> Items => _items;

        /// <summary>The number of tabs.</summary>
        public int Count => _labels.Length;

        /// <summary>
        /// The active tab index. Settable so the caller can restore or persist the selection; setting it directly
        /// does NOT raise <see cref="ChangedThisFrame"/> (only an input tap does). Clamped to a valid index, which
        /// is <c>0 .. Count-1</c> until <see cref="AllowNoActiveTab"/> opens it down to -1.
        /// </summary>
        public int ActiveIndex
        {
            get => ActiveTab;
            set => _activeIndex = Math.Clamp(value, NoActiveTab, _labels.Length - 1);
        }

        // The active tab as everything in this class reads it. The FIELD keeps what was asked for, down to -1, and
        // the floor is applied here on the way out, so whether -1 is honoured depends on AllowNoActiveTab NOW and
        // not on which of the two a caller happened to assign first. An object initializer runs in source order,
        // and a floor applied in the setter made `{ ActiveIndex = NoActiveTab, AllowNoActiveTab = true }` open on
        // tab 0 with nothing to say why.
        int ActiveTab => _activeIndex < 0 && !_allowNoActiveTab ? 0 : _activeIndex;

        /// <summary>The <see cref="ActiveIndex"/> that means no tab is active. Always -1.</summary>
        public const int NoActiveTab = -1;

        bool _allowNoActiveTab;

        /// <summary>
        /// Whether <see cref="ActiveIndex"/> may be <see cref="NoActiveTab"/>. Default FALSE, which is the shipped
        /// rule: the index clamps into <c>0 .. Count-1</c> and exactly one tab is always active, so a bar that
        /// never sets this is unchanged. Set it TRUE for a strip that has a closed state, a collapsed side panel
        /// drawing its tabs with no panel behind any of them. The ORDER it is set in against
        /// <see cref="ActiveIndex"/> does not matter, in an object initializer or anywhere else: the bar remembers
        /// that -1 was asked for and honours it from the moment this is true. Setting it back to false puts a
        /// bar that is on no tab onto the first one for good, so the closed state cannot outlive the opt-in.
        /// </summary>
        /// <remarks>
        /// What -1 does everywhere else is deliberately nothing new. A tap on an enabled tab activates it and
        /// raises <see cref="ChangedThisFrame"/> exactly as a tap from any other tab does, because no tab is
        /// active and so every tab is a change. Nothing here closes the strip on its own: which gesture returns a
        /// panel to its closed state is the host's rule, expressed by assigning <see cref="NoActiveTab"/>. There
        /// is no keyboard or focus navigation on a tab bar to answer for, and the roster is fixed at construction
        /// (<see cref="Items"/> is read-only), so no replacement can strand the active index. A tab going
        /// disabled does not move it either, which is the behaviour a bar already had.
        /// </remarks>
        public bool AllowNoActiveTab
        {
            get => _allowNoActiveTab;
            set
            {
                _allowNoActiveTab = value;
                if (!value && _activeIndex < 0) _activeIndex = 0;
            }
        }

        /// <summary>True only on the frame the active tab changed via an input tap (never via the setter).</summary>
        public bool ChangedThisFrame { get; private set; }

        /// <summary>The rectangle reserved and drawn by the current layout. Equals <see cref="Bounds"/> in the
        /// default even-split layout and is derived from the tab size, columns, spacing, alignment and count in
        /// fixed layout (<see cref="TabStrip.BlockRect"/>).</summary>
        public Rect ContentBounds =>
            UsesFixedLayout ? TabStrip.BlockRect(Bounds, _items.Length, Metrics) : Bounds;

        /// <summary>Create a tab bar from at least one localized label.</summary>
        /// <exception cref="ArgumentNullException"><paramref name="tabLabels"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="tabLabels"/> is empty.</exception>
        public TabBar(IReadOnlyList<LocalizedText> tabLabels, SpriteFont? font = null, Rect bounds = default)
            : this(ToItems(tabLabels), font, bounds)
        {
        }

        /// <summary>Create a tab bar from at least one item. Disabled items draw with disabled theme colours and
        /// consume taps without changing the active index.</summary>
        public TabBar(IReadOnlyList<TabBarItem> items, SpriteFont? font = null, Rect bounds = default)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            if (items.Count == 0) throw new ArgumentException("A TabBar needs at least one tab.", nameof(items));
            _items = new TabBarItem[items.Count];
            _labels = new LocalizedText[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                _items[i] = items[i];
                _labels[i] = items[i].Label;
            }
            Font = font;
            Bounds = bounds;
        }

        /// <summary>
        /// The rectangle of tab <paramref name="index"/> within <see cref="Bounds"/>, evenly split. Uses fractional
        /// edges (<c>X + Width * i/N</c> .. <c>X + Width * (i+1)/N</c>) so tabs abut with no cumulative rounding gap
        /// and the last tab's right edge equals <see cref="Bounds"/>.Right exactly. Pure math: headless-testable.
        /// In the fixed-size layout it is <see cref="TabStrip.TabRect"/> under this bar's
        /// <see cref="Metrics"/>, so an instance and a static hit test cannot drift apart.
        /// </summary>
        /// <returns>The tab's rectangle in the current layout.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside [0, Count).</exception>
        public Rect TabRect(int index)
        {
            if (index < 0 || index >= _labels.Length)
                throw new ArgumentOutOfRangeException(nameof(index));
            return UsesFixedLayout
                ? TabStrip.TabRect(Bounds, index, _items.Length, Metrics)
                : TabStrip.EvenTabRect(Bounds, index, _items.Length);
        }

        /// <summary>
        /// When <see cref="BlocksPointer"/> is set, <see cref="Update"/> reserves <see cref="ContentBounds"/> via
        /// <see cref="Pointer.BlockRegion"/> so a layer beneath can check <see cref="Pointer.IsBlocked"/> and skip
        /// hit-testing under the bar. Default TRUE, unlike <see cref="Panel.BlocksPointer"/> and like
        /// <see cref="ScrollablePanel.BlocksPointer"/>, because a tab bar is a leaf control that has always
        /// reserved its own region and a bar that stopped would start letting the world act on a tab tap. Clear it
        /// for a strip drawn inside a frame that reserves its own bounds, where reserving twice is just a second
        /// region for every layer beneath to test.
        /// </summary>
        public bool BlocksPointer = true;

        /// <summary>
        /// Reserve <see cref="Bounds"/> for click-through (<see cref="Pointer.BlockRegion"/>, unless
        /// <see cref="BlocksPointer"/> is cleared) and hit-test each tab. A valid press-origin tap
        /// (<see cref="Pointer.IsTapIn"/>) on a tab OTHER than the active one makes it active, sets
        /// <see cref="ChangedThisFrame"/>, and returns true. A tap on the already-active tab, or anywhere outside
        /// the bar, changes nothing and returns false. With no tab active
        /// (<see cref="AllowNoActiveTab"/>), every enabled tab is a change.
        /// </summary>
        /// <returns>True on the frame a tap moved the active tab.</returns>
        public bool Update(Pointer pointer)
        {
            _themeUpdate = WidgetFrameState.From(WidgetPaint.FindTheme(Font, _themeBatch));
            ChangedThisFrame = false;
            if (BlocksPointer) pointer.BlockRegion(ContentBounds);
            _hoverIndex = _pressIndex = -1;
            bool changed = false;
            for (int i = 0; i < _labels.Length; i++)
            {
                Rect r = TabRect(i);
                if (pointer.IsHoveringIn(r)) _hoverIndex = i;
                if (pointer.IsPressingIn(r)) _pressIndex = i;
                if (!pointer.IsTapIn(r)) continue;
                if (!_items[i].Enabled)
                {
                    pointer.ConsumeGesture();
                    continue;
                }
                if (i != ActiveTab)
                {
                    _activeIndex = i;
                    ChangedThisFrame = true;
                    changed = true;
                }
            }
            return changed;
        }

        /// <summary>Draw the tab strip as a flat segmented control: per-tab fills plus a single shared border grid.
        /// <paramref name="white"/> is a 1x1 white texture for the fills. Hover/press visuals are the ones cached by
        /// the last <see cref="Update"/>. Requires <see cref="Font"/> (a no-op when unset). A fixed-size strip set
        /// to <see cref="TabBarDrawMode.Flat"/> takes the separated-tab path instead (see
        /// <see cref="DrawMode"/>).</summary>
        /// <param name="batch">An in-progress sprite batch.</param>
        /// <param name="white">A one by one white texture for the fills.</param>
        public void Draw(SpriteBatch batch, Texture2D white)
        {
            _themeBatch = batch;
            if (WidgetPaint.TryOpen(batch, out WidgetPaint paint))
            {
                DrawThemed(paint);
                return;
            }
            if (Font == null) return;

            GuiStyle active = ActiveStyle.Faded(Opacity);
            GuiStyle inactive = InactiveStyle.Faded(Opacity);

            if (UsesFixedLayout)
            {
                if (DrawsFlat)
                {
                    DrawFlat(batch, white, Font);
                    return;
                }
                for (int i = 0; i < _items.Length; i++)
                {
                    bool selected = i == ActiveTab;
                    GuiDraw.DrawButton(batch, white, Font, TabRect(i), _items[i].Label,
                        selected ? active : inactive, _items[i].Enabled, selected,
                        _hoverIndex == i, _pressIndex == i, TextScale);
                }
                return;
            }

            // Whole-unit draw geometry: a shared frame + integer seam edges (see GuiDraw.TabStripDrawGeometry). This
            // removes the sub-pixel blur of fractional TabRect edges in a non-snapping design pass; BodyRect's
            // batch.SnapRect and the SnapLength below add device-pixel snapping on top in a point-space UI pass (both
            // no-ops otherwise). TabRect itself is untouched, so hit-testing keeps its exact contract.
            var (frame, edges) = GuiDraw.TabStripDrawGeometry(Bounds, _labels.Length);
            float t = batch.SnapLength(1f, minDevicePixels: 1f);

            // 1) Tab bodies: flat fills in the resolved state colour (selected wins over press/hover, as DrawButton).
            for (int i = 0; i < _labels.Length; i++)
            {
                GuiStyle s = i == ActiveTab ? active : inactive;
                Vector4 fill = !_items[i].Enabled ? s.DisabledFill
                    : i == ActiveTab ? s.SelectedFill
                    : _pressIndex == i ? s.Press
                    : _hoverIndex == i ? s.Hover
                    : s.Fill;
                GuiDraw.Fill(batch, white, BodyRect(batch, frame, edges, i), fill);
            }

            // 2) One shared frame + one 1-unit divider per interior seam, drawn once so no seam is doubled. The two
            // seams bounding the active tab are left to its accent border below (drawing both would re-double them).
            GuiDraw.Border(batch, white, frame, 1f, inactive.Border);
            // With no tab active there is no accent outline to leave room for, so every seam is drawn here.
            bool accented = ActiveTab >= 0 && _items[ActiveTab].Enabled;
            for (int i = 1; i < _labels.Length; i++)
            {
                if (accented && (i == ActiveTab || i == ActiveTab + 1)) continue;
                GuiDraw.Fill(batch, white, batch.SnapRect(new Rect(edges[i], frame.Y, t, frame.Height)), inactive.Border);
            }

            // 3) Active tab accent border on top, so it reads cleanly over the shared frame.
            if (accented)
                GuiDraw.Border(batch, white, BodyRect(batch, frame, edges, ActiveTab), 1f, active.SelectedBorder);

            // 4) Centred labels per snapped body.
            for (int i = 0; i < _labels.Length; i++)
            {
                Rect body = BodyRect(batch, frame, edges, i);
                GuiStyle style = i == ActiveTab ? active : inactive;
                Vector4 text = _items[i].Enabled ? style.Text : style.DisabledText;
                string str = _labels[i].Resolve();
                Vector2 pos = GuiDraw.AlignedTextPos(body, Font.Measure(str), Font.LineHeight, GuiAlign.Center, TextScale);
                batch.DrawString(Font, str, pos, (Color)text, TextScale);
            }
        }

        // The device-snapped draw rect for tab `index`: its two whole-unit seam edges across the frame's vertical
        // extent. A no-op snap outside a point-space UI pass, so the design-space rect is the whole-unit geometry.
        static Rect BodyRect(SpriteBatch batch, Rect frame, float[] edges, int index) =>
            batch.SnapRect(new Rect(edges[index], frame.Y, edges[index + 1] - edges[index], frame.Height));

        bool UsesFixedLayout => TabWidth > 0f && TabHeight > 0f;

        internal (Vector4 Fill, Vector4 Text) ResolveVisual(int index)
        {
            if (index < 0 || index >= _items.Length) throw new ArgumentOutOfRangeException(nameof(index));
            bool selected = index == ActiveTab;
            GuiStyle style = (selected ? ActiveStyle : InactiveStyle).Faded(Opacity);
            Vector4 fill = !_items[index].Enabled ? style.DisabledFill
                : selected ? style.SelectedFill
                : _pressIndex == index ? style.Press
                : _hoverIndex == index ? style.Hover
                : style.Fill;
            return (fill, _items[index].Enabled ? style.Text : style.DisabledText);
        }

        static IReadOnlyList<TabBarItem> ToItems(IReadOnlyList<LocalizedText> labels)
        {
            if (labels == null) throw new ArgumentNullException(nameof(labels));
            var items = new TabBarItem[labels.Count];
            for (int i = 0; i < labels.Count; i++) items[i] = new TabBarItem(labels[i]);
            return items;
        }
    }
}
