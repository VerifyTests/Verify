public class FailFast
{
    #region FailFast

    public static class ModuleInitializer
    {
        [ModuleInitializer]
        public static void Init() =>
            VerifierSettings.FailFast();
    }

    #endregion
}
