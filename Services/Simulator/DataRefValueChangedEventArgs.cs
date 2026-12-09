namespace ACL_SIM_2.Services.Simulator
{
    /// <summary>
    /// Event args for data reference value changes.
    /// </summary>
    public class DataRefValueChangedEventArgs : EventArgs
    {
        public string DataRefName { get; }
        public double Value { get; }

        public DataRefValueChangedEventArgs(string dataRefName, double value)
        {
            DataRefName = dataRefName;
            Value = value;
        }
    }
}
