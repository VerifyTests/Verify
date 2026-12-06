public class AssertOnly
{
    #region AssertOnly

    public static class ModuleInitializer
    {
        [ModuleInitializer]
        public static void Init() =>
            VerifierSettings.AssertOnly();
    }

    #endregion
}
