namespace Server.AssociationsApp;

/// <summary>
/// The write to the Associations app could not be done or was rolled back.
/// The message is written for the person confirming the stage and is safe to
/// show.
/// </summary>
public sealed class AssociationsAppWriteException(string message, Exception? innerException = null)
    : Exception(message, innerException);
