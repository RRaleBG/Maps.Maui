namespace Maps.Maui.Views
{
    public partial class MainPage : ContentPage
    {
        private int _count;

        public MainPage()
        {
            InitializeComponent();

            var mapControl = new Mapsui.UI.Maui.MapControl();

            mapControl.Map?.Layers.Add(Mapsui.Tiling.OpenStreetMap.CreateTileLayer());

            Content = mapControl;
        }


    }
}
