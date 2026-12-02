namespace BhudLens.UI {
    internal readonly struct FeatureStatus {

        public readonly string         Name;
        public readonly IndicatorState State;
        public readonly string         Details;

        public FeatureStatus(string name, IndicatorState state, string details) {
            this.Name    = name;
            this.State   = state;
            this.Details = details;
        }

    }
}
