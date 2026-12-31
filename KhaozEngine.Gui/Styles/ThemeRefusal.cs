namespace KhaozEngine.Gui.Styles;

/// <summary>Why a theme was refused.</summary>
internal enum ThemeRefusal
{
    /// <summary>A value passes a limit, named by Limit, Maximum and Found.</summary>
    LimitPassed,
    /// <summary>No theme is registered with this name.</summary>
    ThemeUnknown,
    /// <summary>A theme extends itself, directly or through others.</summary>
    ThemeCircle,
    /// <summary>The path of a file is not a plain path below the theme's folder.</summary>
    PathForm,
    /// <summary>A file that the theme names is not there.</summary>
    FileMissing,
    /// <summary>The file is there with other capital letters.</summary>
    FileLetterCase,
    /// <summary>The file or a folder on the way to it is a link.</summary>
    FileIsLink,
    /// <summary>The name belongs to a folder or a device.</summary>
    FileNotPlain,
    /// <summary>The file has no content.</summary>
    FileEmpty,
    /// <summary>The system does not let the file be read.</summary>
    FileUnreadable,
    /// <summary>The file of a picture does not start like a PNG.</summary>
    PictureForm,
    /// <summary>The file is not JSON. Line and Column name the place.</summary>
    JsonForm,
    /// <summary>A text in the file is not valid Unicode.</summary>
    TextInvalid,
    /// <summary>The number of the form is missing or not known.</summary>
    FormatUnsupported,
    /// <summary>The form has no such key at this place.</summary>
    KeyUnknown,
    /// <summary>A value is given twice.</summary>
    KeyTwice,
    /// <summary>A value that must be there is missing.</summary>
    ValueMissing,
    /// <summary>A value has the wrong JSON type.</summary>
    ValueKind,
    /// <summary>A list has the wrong number of entries, named by Minimum, Maximum and Found.</summary>
    ValueCount,
    /// <summary>A name does not follow the rule for names.</summary>
    NameForm,
    /// <summary>A word is none of those that the form allows here.</summary>
    WordUnknown,
    /// <summary>A colour is neither #rrggbb nor #rrggbbaa.</summary>
    ColorForm,
    /// <summary>The letter of an icon is not a Unicode scalar in 4 to 6 hex figures.</summary>
    IconLetter,
    /// <summary>A number is not finite.</summary>
    NumberNotFinite,
    /// <summary>A number lies outside Minimum and Maximum.</summary>
    NumberOutOfRange,
    /// <summary>A number must be whole here.</summary>
    NumberNotWhole,
    /// <summary>The offsets of a gradient do not rise.</summary>
    StopsOrder,
    /// <summary>No colour has this name.</summary>
    ColorUnknown,
    /// <summary>No size has this name.</summary>
    SizeUnknown,
    /// <summary>Names of colours or sizes lead back to themselves.</summary>
    AliasCircle,
    /// <summary>No font has this name.</summary>
    FontUnknown,
    /// <summary>No picture has this name.</summary>
    PictureUnknown,
    /// <summary>No text style has this name.</summary>
    TextUnknown,
    /// <summary>No style has the name of this parent.</summary>
    ParentUnknown,
    /// <summary>Parents lead back to themselves.</summary>
    ParentCircle,
    /// <summary>The style box or the text style text is missing.</summary>
    RootMissing,
    /// <summary>The cuts of a picture are larger than the picture.</summary>
    CutTooLarge,
    /// <summary>The margin of a picture leaves nothing of it.</summary>
    MarginTooLarge,
    /// <summary>The margin of a picture is larger than the cut on the same side.</summary>
    MarginPastCut,
    /// <summary>A picture that repeats its middle has no middle.</summary>
    MiddleMissing,
    /// <summary>The cuts do not tell in which direction the three parts lie.</summary>
    PartsDirectionUnknown,
    /// <summary>The columns and rows of the frames do not divide the picture.</summary>
    FramesUneven,
    /// <summary>A picture in three parts lies across the edge that it runs along.</summary>
    EdgeDirection,
    /// <summary>A placed picture reaches over a side where only a move is possible.</summary>
    OverNotPossible,
    /// <summary>The low strength of a pulse is above its high strength.</summary>
    PulseOrder,
    /// <summary>A picture could not be decoded as the PNG that the reader admitted.</summary>
    PictureDecode,
    /// <summary>The decoded sides differ from the admitted file header.</summary>
    PictureDimensionsChanged,
    /// <summary>A picture or its mix group cannot fit within the atlas limits.</summary>
    PictureAtlasCapacity,
    /// <summary>An atlas texture could not be created or uploaded.</summary>
    PictureUpload,
    /// <summary>A file changed while its theme was prepared.</summary>
    FileChanged,
    /// <summary>The native renderer could not open the font.</summary>
    FontDecode,
    /// <summary>The icon font has no outline for the mapped letter.</summary>
    IconGlyphMissing,
}
