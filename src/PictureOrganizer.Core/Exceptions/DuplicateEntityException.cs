namespace PictureOrganizer.Core.Exceptions;

/// <summary>Thrown when inserting an entity violates a catalog uniqueness rule.</summary>
public sealed class DuplicateEntityException : Exception
{
    public DuplicateEntityException(string message) : base(message)
    {
    }
}
