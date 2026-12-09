namespace ACL_SIM_2.Services.Diagnostics
{
    public enum TrimJumpKind
    {
        /// <summary>The control moved against the trim direction (from where it was when the trim started or reversed).</summary>
        WrongWay,
        /// <summary>The control moved much faster than a trim moves it.</summary>
        Fast
    }
}
