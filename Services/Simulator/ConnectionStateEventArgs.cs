namespace ACL_SIM_2.Services.Simulator
{
    /// <summary>
    /// Event args for simulator connection state changes.
    /// </summary>
    public class ConnectionStateEventArgs : EventArgs
    {
        public ConnectionState State { get; }
        public string Message { get; }

        public ConnectionStateEventArgs(ConnectionState state, string message)
        {
            State = state;
            Message = message;
        }
    }
}
