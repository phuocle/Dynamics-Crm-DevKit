namespace DynamicsCrm.DevKit.Cli.Tasks.Tool
{
    public enum DocumentMethodMessage
    {
        Create,
        Update,
        CreateUpdate,
        Delete,
        Retrieve,
        RetrieveMultiple,
        Action,
        Others
    }

    public enum DocumentMethodStage
    {
        PreValidation,
        Pre,
        PostSync,
        PostAsync
    }
}
