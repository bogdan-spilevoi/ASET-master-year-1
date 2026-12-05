namespace SmartLost.Contracts.Listings;

public static class GeoCoordinates
{
    public const double EarthRadiusMeters = 6371008.8;
    public const double RadiansPerDegree = Math.PI / 180;

    public static bool IsValid(double? latitude, double? longitude)
    {
        return latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;
    }

    public static double DistanceMeters(double latitude, double longitude, double otherLatitude, double otherLongitude)
    {
        double sinLatitude = Math.Sin((otherLatitude - latitude) * RadiansPerDegree / 2);
        double sinLongitude = Math.Sin((otherLongitude - longitude) * RadiansPerDegree / 2);
        double haversine = (sinLatitude * sinLatitude) + (Math.Cos(latitude * RadiansPerDegree) *
            Math.Cos(otherLatitude * RadiansPerDegree) * sinLongitude * sinLongitude);
        return 2 * EarthRadiusMeters * Math.Asin(Math.Sqrt(Math.Clamp(haversine, 0, 1)));
    }
}
