namespace KhaozEngine.Render3D;

/// <summary>The reason a GltfImport input was refused.</summary>
public enum GltfImportRefusal
{
    /// <summary>Refuses model data that fails strict import validation.</summary>
    ValidationFailed,

    /// <summary>Refuses malformed imported model data.</summary>
    MalformedModel,

    /// <summary>Refuses a rigid import with no triangle geometry.</summary>
    NoTriangles,

    /// <summary>Refuses an import with no usable skinned geometry.</summary>
    NoSkinnedMesh,

    /// <summary>Refuses a skin larger than the renderer joint limit.</summary>
    SkinJointLimitExceeded,

    /// <summary>Refuses a vertex influence outside the imported skin joint count.</summary>
    SkinJointIndexOutsideRange,

    /// <summary>Refuses an image URI that names a resource outside the binary glTF bytes.</summary>
    ExternalImageInByteImport,

    /// <summary>Refuses a model that exceeds a reader limit.</summary>
    LimitExceeded,

    /// <summary>Refuses an external resource disallowed by the caller's file policy.</summary>
    ExternalFileDenied,

    /// <summary>Refuses an external resource that is not a regular file.</summary>
    ExternalFileNotRegular,
}
