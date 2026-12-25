namespace Lexicon.Application.Common.Exceptions;

public sealed class LexiconNotFoundException : Exception
{
    public LexiconNotFoundException(string message) : base(message)
    {
    }
}

public sealed class LexiconSecurityException : Exception
{
    public LexiconSecurityException(string message) : base(message)
    {
    }
}
