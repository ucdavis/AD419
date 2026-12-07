namespace Server.AssociationsApp;

/// <summary>
/// A column of an Associations app table as defined on donbot, read from its
/// catalog at write time. MaxLength is in characters and null for types
/// without one or for (max).
/// </summary>
public sealed record TargetColumn(
    string Table,
    string Name,
    string SqlType,
    int? MaxLength,
    byte? Precision,
    byte? Scale,
    bool IsNullable,
    bool IsIdentity);
