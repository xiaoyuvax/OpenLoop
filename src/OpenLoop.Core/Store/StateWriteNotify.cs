namespace OpenLoop.Core.Store
{
    public static class StateWriteNotify
    {
        public static Action<string, string> Handler;

        public static void Raise(string workspace, string reason)
        {
            if (string.IsNullOrWhiteSpace(workspace)) return;
            try
            {
                Handler?.Invoke(workspace, reason);
            }
            catch
            {
            }
        }
    }
}
