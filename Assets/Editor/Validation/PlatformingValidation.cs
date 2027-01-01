namespace FFOne.Editor
{
    public static class PlatformingValidation
    {
        // Batch entry point for the --platforming and --zipline player checks.
        // The controller and both avatar overrides must be published in the same catalog.
        public static void Build()
        {
            PlayerAnimatorSetup.Validate();
            NativeUiValidationBuild.BuildWithUpdatedContent();
        }
    }
}
