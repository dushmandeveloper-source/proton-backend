namespace Web_Backend.Classes
{
    // The organisation name shown on screens ("Proton Admin", "Proton Support"...).
    // Each deployment sets ApplicationSettings:BrandName in its own
    // appsettings.Production.json; blank/missing = "Proton" (the original client).
    public static class Brand
    {
        public static string Name
        {
            get
            {
                var n = SettingHelper.Configuration?["ApplicationSettings:BrandName"];
                return string.IsNullOrWhiteSpace(n) ? "Proton" : n.Trim();
            }
        }

        public static string Support => Name + " Support";
    }
}
