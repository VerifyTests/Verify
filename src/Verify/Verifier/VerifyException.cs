namespace VerifyTests;

class VerifyException(string message, Exception? innerException = null) :
    Exception(message, innerException)
{
    public override string StackTrace => "";
}