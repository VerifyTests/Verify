public class OmitTrailingIndentSpace
{
    #region OmitTrailingIndentSpace

    public static class ModuleInitializer
    {
        [ModuleInitializer]
        public static void Init() =>
            VerifierSettings.AddExtraSettings(
                _ => _.OmitTrailingIndentSpace = true);
    }

    #endregion
}
