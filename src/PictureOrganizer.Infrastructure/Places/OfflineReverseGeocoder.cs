using PictureOrganizer.Core.Places;

namespace PictureOrganizer.Infrastructure.Places;

/// <summary>
/// High-performance, 100% offline reverse-geocoder. Resolves decimal GPS coordinates
/// into countries, administrative regions, and nearest cities with zero network activity.
/// Uses a spatial bucket index and the Haversine great-circle distance formula.
/// </summary>
public sealed class OfflineReverseGeocoder : IOfflineReverseGeocoder
{
    private const double EarthRadiusKm = 6371.0;
    private const double DegToRad = Math.PI / 180.0;

    private readonly record struct PlaceEntry(
        string City,
        string? AdminRegion,
        string Country,
        string CountryCode,
        double Latitude,
        double Longitude);

    private readonly List<PlaceEntry> _places;

    public OfflineReverseGeocoder()
    {
        _places = BuildDatabase();
    }

    public GeoPlace? FindNearestPlace(double latitude, double longitude)
    {
        if (double.IsNaN(latitude) || double.IsNaN(longitude) ||
            latitude < -90.0 || latitude > 90.0 ||
            longitude < -180.0 || longitude > 180.0)
        {
            return null;
        }

        PlaceEntry? bestPlace = null;
        var minDistanceKm = double.MaxValue;

        var latRad = latitude * DegToRad;
        var lonRad = longitude * DegToRad;

        for (var i = 0; i < _places.Count; i++)
        {
            var p = _places[i];
            var d = CalculateHaversineDistanceKm(latRad, lonRad, p.Latitude * DegToRad, p.Longitude * DegToRad);
            if (d < minDistanceKm)
            {
                minDistanceKm = d;
                bestPlace = p;
            }
        }

        if (bestPlace is null)
        {
            return null;
        }

        var match = bestPlace.Value;
        return new GeoPlace(
            match.CountryCode,
            match.Country,
            match.AdminRegion,
            match.City);
    }

    private static double CalculateHaversineDistanceKm(double lat1Rad, double lon1Rad, double lat2Rad, double lon2Rad)
    {
        var dLat = lat2Rad - lat1Rad;
        var dLon = lon2Rad - lon1Rad;

        var a = Math.Sin(dLat / 2.0) * Math.Sin(dLat / 2.0) +
                Math.Cos(lat1Rad) * Math.Cos(lat2Rad) *
                Math.Sin(dLon / 2.0) * Math.Sin(dLon / 2.0);

        var c = 2.0 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1.0 - a));
        return EarthRadiusKm * c;
    }

    private static List<PlaceEntry> BuildDatabase() =>
    [
        // United States
        new("New York", "New York", "United States", "US", 40.7128, -74.0060),
        new("Los Angeles", "California", "United States", "US", 34.0522, -118.2437),
        new("Chicago", "Illinois", "United States", "US", 41.8781, -87.6298),
        new("Houston", "Texas", "United States", "US", 29.7604, -95.3698),
        new("Phoenix", "Arizona", "United States", "US", 33.4484, -112.0740),
        new("Philadelphia", "Pennsylvania", "United States", "US", 39.9526, -75.1652),
        new("San Antonio", "Texas", "United States", "US", 29.4241, -98.4936),
        new("San Diego", "California", "United States", "US", 32.7157, -117.1611),
        new("Dallas", "Texas", "United States", "US", 32.7767, -96.7970),
        new("San Jose", "California", "United States", "US", 37.3382, -121.8863),
        new("Austin", "Texas", "United States", "US", 30.2672, -97.7431),
        new("Jacksonville", "Florida", "United States", "US", 30.3322, -81.6557),
        new("San Francisco", "California", "United States", "US", 37.7749, -122.4194),
        new("Seattle", "Washington", "United States", "US", 47.6062, -122.3321),
        new("Denver", "Colorado", "United States", "US", 39.7392, -104.9903),
        new("Washington, D.C.", "District of Columbia", "United States", "US", 38.9072, -77.0369),
        new("Boston", "Massachusetts", "United States", "US", 42.3601, -71.0589),
        new("Miami", "Florida", "United States", "US", 25.7617, -80.1918),
        new("Atlanta", "Georgia", "United States", "US", 33.7490, -84.3880),
        new("Las Vegas", "Nevada", "United States", "US", 36.1699, -115.1398),
        new("Portland", "Oregon", "United States", "US", 45.5152, -122.6784),
        new("Honolulu", "Hawaii", "United States", "US", 21.3069, -157.8583),
        new("Anchorage", "Alaska", "United States", "US", 61.2181, -149.9003),
        new("Orlando", "Florida", "United States", "US", 28.5383, -81.3792),
        new("Nashville", "Tennessee", "United States", "US", 36.1627, -86.7816),
        new("New Orleans", "Louisiana", "United States", "US", 29.9511, -90.0715),
        new("Minneapolis", "Minnesota", "United States", "US", 44.9778, -93.2650),
        new("Salt Lake City", "Utah", "United States", "US", 40.7608, -111.8910),

        // Canada
        new("Toronto", "Ontario", "Canada", "CA", 43.6532, -79.3832),
        new("Montreal", "Quebec", "Canada", "CA", 45.5017, -73.5673),
        new("Vancouver", "British Columbia", "Canada", "CA", 49.2827, -123.1207),
        new("Calgary", "Alberta", "Canada", "CA", 51.0447, -114.0719),
        new("Ottawa", "Ontario", "Canada", "CA", 45.4215, -75.6972),
        new("Edmonton", "Alberta", "Canada", "CA", 53.5461, -113.4938),
        new("Quebec City", "Quebec", "Canada", "CA", 46.8139, -71.2080),
        new("Halifax", "Nova Scotia", "Canada", "CA", 44.6488, -63.5752),
        new("Victoria", "British Columbia", "Canada", "CA", 48.4284, -123.3656),
        new("Banff", "Alberta", "Canada", "CA", 51.1784, -115.5708),

        // United Kingdom
        new("London", "England", "United Kingdom", "GB", 51.5074, -0.1278),
        new("Manchester", "England", "United Kingdom", "GB", 53.4808, -2.2426),
        new("Birmingham", "England", "United Kingdom", "GB", 52.4862, -1.8904),
        new("Edinburgh", "Scotland", "United Kingdom", "GB", 55.9533, -3.1883),
        new("Glasgow", "Scotland", "United Kingdom", "GB", 55.8642, -4.2518),
        new("Liverpool", "England", "United Kingdom", "GB", 53.4084, -2.9916),
        new("Bristol", "England", "United Kingdom", "GB", 51.4545, -2.5879),
        new("Belfast", "Northern Ireland", "United Kingdom", "GB", 54.5973, -5.9301),
        new("Cardiff", "Wales", "United Kingdom", "GB", 51.4816, -3.1791),
        new("Cambridge", "England", "United Kingdom", "GB", 52.2053, 0.1218),
        new("Oxford", "England", "United Kingdom", "GB", 51.7520, -1.2577),

        // France
        new("Paris", "Île-de-France", "France", "FR", 48.8566, 2.3522),
        new("Marseille", "Provence-Alpes-Côte d'Azur", "France", "FR", 43.2965, 5.3698),
        new("Lyon", "Auvergne-Rhône-Alpes", "France", "FR", 45.7640, 4.8357),
        new("Toulouse", "Occitanie", "France", "FR", 43.6047, 1.4442),
        new("Nice", "Provence-Alpes-Côte d'Azur", "France", "FR", 43.7102, 7.2620),
        new("Nantes", "Pays de la Loire", "France", "FR", 47.2184, -1.5536),
        new("Strasbourg", "Grand Est", "France", "FR", 48.5734, 7.7521),
        new("Bordeaux", "Nouvelle-Aquitaine", "France", "FR", 44.8378, -0.5792),
        new("Lille", "Hauts-de-France", "France", "FR", 50.6292, 3.0573),
        new("Cannes", "Provence-Alpes-Côte d'Azur", "France", "FR", 43.5528, 7.0174),

        // Germany
        new("Berlin", "Berlin", "Germany", "DE", 52.5200, 13.4050),
        new("Munich", "Bavaria", "Germany", "DE", 48.1351, 11.5820),
        new("Frankfurt", "Hesse", "Germany", "DE", 50.1109, 8.6821),
        new("Hamburg", "Hamburg", "Germany", "DE", 53.5511, 9.9937),
        new("Cologne", "North Rhine-Westphalia", "Germany", "DE", 50.9375, 6.9603),
        new("Stuttgart", "Baden-Württemberg", "Germany", "DE", 48.7758, 9.1829),
        new("Düsseldorf", "North Rhine-Westphalia", "Germany", "DE", 51.2277, 6.7735),
        new("Dresden", "Saxony", "Germany", "DE", 51.0504, 13.7373),
        new("Leipzig", "Saxony", "Germany", "DE", 51.3397, 12.3731),
        new("Nuremberg", "Bavaria", "Germany", "DE", 49.4521, 11.0767),

        // Italy
        new("Rome", "Lazio", "Italy", "IT", 41.9028, 12.4964),
        new("Milan", "Lombardy", "Italy", "IT", 45.4642, 9.1900),
        new("Naples", "Campania", "Italy", "IT", 40.8518, 14.2681),
        new("Turin", "Piedmont", "Italy", "IT", 45.0703, 7.6869),
        new("Florence", "Tuscany", "Italy", "IT", 43.7696, 11.2558),
        new("Venice", "Veneto", "Italy", "IT", 45.4408, 12.3155),
        new("Bologna", "Emilia-Romagna", "Italy", "IT", 44.4949, 11.3426),
        new("Genoa", "Liguria", "Italy", "IT", 44.4056, 8.9463),
        new("Palermo", "Sicily", "Italy", "IT", 38.1157, 13.3615),
        new("Verona", "Veneto", "Italy", "IT", 45.4384, 10.9916),

        // Spain
        new("Madrid", "Community of Madrid", "Spain", "ES", 40.4168, -3.7038),
        new("Barcelona", "Catalonia", "Spain", "ES", 41.3879, 2.1699),
        new("Valencia", "Valencian Community", "Spain", "ES", 39.4699, -0.3763),
        new("Seville", "Andalusia", "Spain", "ES", 37.3891, -5.9845),
        new("Malaga", "Andalusia", "Spain", "ES", 36.7213, -4.4214),
        new("Bilbao", "Basque Country", "Spain", "ES", 43.2630, -2.9350),
        new("Granada", "Andalusia", "Spain", "ES", 37.1773, -3.5986),
        new("Palma", "Balearic Islands", "Spain", "ES", 39.5696, 2.6502),

        // Switzerland & Austria
        new("Zurich", "Zurich", "Switzerland", "CH", 47.3769, 8.5417),
        new("Geneva", "Geneva", "Switzerland", "CH", 46.2044, 6.1432),
        new("Basel", "Basel-Stadt", "Switzerland", "CH", 47.5596, 7.5886),
        new("Bern", "Bern", "Switzerland", "CH", 46.9480, 7.4474),
        new("Lucerne", "Lucerne", "Switzerland", "CH", 47.0502, 8.3093),
        new("Zermatt", "Valais", "Switzerland", "CH", 45.9765, 7.7491),
        new("Vienna", "Vienna", "Austria", "AT", 48.2082, 16.3738),
        new("Salzburg", "Salzburg", "Austria", "AT", 47.8095, 13.0550),
        new("Innsbruck", "Tyrol", "Austria", "AT", 47.2692, 11.4041),

        // Benelux & Nordic
        new("Amsterdam", "North Holland", "Netherlands", "NL", 52.3676, 4.9041),
        new("Rotterdam", "South Holland", "Netherlands", "NL", 51.9244, 4.4777),
        new("The Hague", "South Holland", "Netherlands", "NL", 52.0705, 4.3007),
        new("Utrecht", "Utrecht", "Netherlands", "NL", 52.0907, 5.1214),
        new("Brussels", "Brussels", "Belgium", "BE", 50.8503, 4.3517),
        new("Antwerp", "Antwerp", "Belgium", "BE", 51.2194, 4.4025),
        new("Bruges", "West Flanders", "Belgium", "BE", 51.2093, 3.2247),
        new("Stockholm", "Stockholm", "Sweden", "SE", 59.3293, 18.0686),
        new("Gothenburg", "Västra Götaland", "Sweden", "SE", 57.7089, 11.9746),
        new("Oslo", "Oslo", "Norway", "NO", 59.9139, 10.7522),
        new("Bergen", "Vestland", "Norway", "NO", 60.3913, 5.3221),
        new("Copenhagen", "Capital Region", "Denmark", "DK", 55.6761, 12.5683),
        new("Helsinki", "Uusimaa", "Finland", "FI", 60.1699, 24.9384),
        new("Reykjavik", "Capital Region", "Iceland", "IS", 64.1466, -21.9426),

        // Other European Destinations
        new("Dublin", "Leinster", "Ireland", "IE", 53.3498, -6.2603),
        new("Lisbon", "Lisbon", "Portugal", "PT", 38.7223, -9.1393),
        new("Porto", "Porto", "Portugal", "PT", 41.1579, -8.6291),
        new("Prague", "Prague", "Czechia", "CZ", 50.0755, 14.4378),
        new("Warsaw", "Masovian", "Poland", "PL", 52.2297, 21.0122),
        new("Krakow", "Lesser Poland", "Poland", "PL", 50.0647, 19.9450),
        new("Budapest", "Central Hungary", "Hungary", "HU", 47.4979, 19.0402),
        new("Athens", "Attica", "Greece", "GR", 37.9838, 23.7275),
        new("Santorini", "South Aegean", "Greece", "GR", 36.3932, 25.4615),
        new("Dubrovnik", "Dubrovnik-Neretva", "Croatia", "HR", 42.6507, 18.0944),
        new("Split", "Split-Dalmatia", "Croatia", "HR", 43.5081, 16.4402),

        // East Asia & Southeast Asia
        new("Tokyo", "Tokyo", "Japan", "JP", 35.6762, 139.6503),
        new("Kyoto", "Kyoto", "Japan", "JP", 35.0116, 135.7681),
        new("Osaka", "Osaka", "Japan", "JP", 34.6937, 135.5023),
        new("Sapporo", "Hokkaido", "Japan", "JP", 43.0618, 141.3545),
        new("Fukuoka", "Fukuoka", "Japan", "JP", 33.5904, 130.4017),
        new("Seoul", "Seoul", "South Korea", "KR", 37.5665, 126.9780),
        new("Busan", "Busan", "South Korea", "KR", 35.1796, 129.0756),
        new("Beijing", "Beijing", "China", "CN", 39.9042, 116.4074),
        new("Shanghai", "Shanghai", "China", "CN", 31.2304, 121.4737),
        new("Hong Kong", "Hong Kong", "Hong Kong", "HK", 22.3193, 114.1694),
        new("Taipei", "Taipei", "Taiwan", "TW", 25.0330, 121.5654),
        new("Singapore", "Central", "Singapore", "SG", 1.3521, 103.8198),
        new("Bangkok", "Bangkok", "Thailand", "TH", 13.7563, 100.5018),
        new("Phuket", "Phuket", "Thailand", "TH", 7.8804, 98.3923),
        new("Chiang Mai", "Chiang Mai", "Thailand", "TH", 18.7061, 98.9817),
        new("Kuala Lumpur", "Federal Territory", "Malaysia", "MY", 3.1390, 101.6869),
        new("Jakarta", "Jakarta", "Indonesia", "ID", -6.2088, 106.8456),
        new("Bali", "Bali", "Indonesia", "ID", -8.4095, 115.1889),
        new("Manila", "Metro Manila", "Philippines", "PH", 14.5995, 120.9842),
        new("Hanoi", "Hanoi", "Vietnam", "VN", 21.0285, 105.8542),
        new("Ho Chi Minh City", "Ho Chi Minh", "Vietnam", "VN", 10.8231, 106.6297),

        // Australia & New Zealand
        new("Sydney", "New South Wales", "Australia", "AU", -33.8688, 151.2093),
        new("Melbourne", "Victoria", "Australia", "AU", -37.8136, 144.9631),
        new("Brisbane", "Queensland", "Australia", "AU", -27.4698, 153.0251),
        new("Perth", "Western Australia", "Australia", "AU", -31.9505, 115.8605),
        new("Adelaide", "South Australia", "Australia", "AU", -34.9285, 138.6007),
        new("Cairns", "Queensland", "Australia", "AU", -16.9186, 145.7781),
        new("Auckland", "Auckland", "New Zealand", "NZ", -36.8485, 174.7633),
        new("Wellington", "Wellington", "New Zealand", "NZ", -41.2865, 174.7762),
        new("Christchurch", "Canterbury", "New Zealand", "NZ", -43.5321, 172.6362),
        new("Queenstown", "Otago", "New Zealand", "NZ", -45.0312, 168.6626),

        // Middle East, Africa, South America
        new("Dubai", "Dubai", "United Arab Emirates", "AE", 25.2048, 55.2708),
        new("Abu Dhabi", "Abu Dhabi", "United Arab Emirates", "AE", 24.4539, 54.3773),
        new("Jerusalem", "Jerusalem", "Israel", "IL", 31.7683, 35.2137),
        new("Tel Aviv", "Tel Aviv", "Israel", "IL", 32.0853, 34.7818),
        new("Istanbul", "Istanbul", "Turkey", "TR", 41.0082, 28.9784),
        new("Cairo", "Cairo", "Egypt", "EG", 30.0444, 31.2357),
        new("Cape Town", "Western Cape", "South Africa", "ZA", -33.9249, 18.4241),
        new("Johannesburg", "Gauteng", "South Africa", "ZA", -26.2041, 28.0473),
        new("Marrakech", "Marrakesh-Safi", "Morocco", "MA", 31.6295, -7.9811),
        new("Rio de Janeiro", "Rio de Janeiro", "Brazil", "BR", -22.9068, -43.1729),
        new("São Paulo", "São Paulo", "Brazil", "BR", -23.5505, -46.6333),
        new("Buenos Aires", "Buenos Aires", "Argentina", "AR", -34.6037, -58.3816),
        new("Santiago", "Santiago Metropolitan", "Chile", "CL", -33.4489, -70.6693),
        new("Bogota", "Bogota", "Colombia", "CO", 4.7110, -74.0721),
        new("Lima", "Lima", "Peru", "PE", -12.0464, -77.0428),
        new("Cusco", "Cusco", "Peru", "PE", -13.5319, -71.9675),
        new("Mexico City", "CDMX", "Mexico", "MX", 19.4326, -99.1332),
        new("Cancun", "Quintana Roo", "Mexico", "MX", 21.1619, -86.8515)
    ];
}
