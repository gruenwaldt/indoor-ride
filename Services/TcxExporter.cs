using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using IndoorRide.Models;

namespace IndoorRide.Services;

public static class TcxExporter
{
    private static readonly XNamespace Tcx = "http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly XNamespace Tpx = "http://www.garmin.com/xmlschemas/ActivityExtension/v2";

    public static void Export(RideSnapshot ride, string filePath)
    {
        var document = CreateDocument(ride);
        var settings = new XmlWriterSettings { Encoding = System.Text.Encoding.UTF8, Indent = true };
        using var writer = XmlWriter.Create(filePath, settings);
        document.Save(writer);
    }

    public static void ExportAtomically(RideSnapshot ride, string filePath)
    {
        var temporaryPath = $"{filePath}.writing";
        var document = CreateDocument(ride);
        var settings = new XmlWriterSettings { Encoding = System.Text.Encoding.UTF8, Indent = true };
        using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var writer = XmlWriter.Create(stream, settings))
            {
                document.Save(writer);
            }

            stream.Flush(flushToDisk: true);
        }

        File.Move(temporaryPath, filePath, overwrite: true);
    }

    private static XDocument CreateDocument(RideSnapshot ride)
    {
        if (ride.Samples.Count == 0 ||
            !ride.Samples.Any(sample =>
                sample.RawWatts is not null ||
                sample.CadenceRpm is not null ||
                sample.SpeedKph is not null ||
                sample.DistanceMeters is not null))
        {
            throw new InvalidOperationException("Die Aufzeichnung enthält noch keine Telemetriedaten.");
        }

        var samples = ride.Samples;
        var start = samples[0].Timestamp;
        var trackpoints = new List<XElement>(samples.Count);
        double estimatedDistance = 0;
        double? latestMeasuredDistance = null;
        TimeSpan? previousActiveTime = null;
        foreach (var sample in samples)
        {
            if (sample.DistanceMeters is { } measuredDistance)
            {
                latestMeasuredDistance = measuredDistance;
            }

            if (sample.DistanceMeters is null && sample.SpeedKph is { } speedKph && previousActiveTime is { } previous)
            {
                var seconds = Math.Max(0, (sample.ActiveTime - previous).TotalSeconds);
                estimatedDistance += speedKph / 3.6 * seconds;
            }

            double? distance = sample.DistanceMeters is { } measured
                ? measured
                : sample.SpeedKph is null ? null : estimatedDistance;

            var trackpoint = new XElement(Tcx + "Trackpoint",
                new XElement(Tcx + "Time", FormatTimestamp(sample.Timestamp)));
            if (distance is { } meters)
            {
                trackpoint.Add(new XElement(Tcx + "DistanceMeters", meters.ToString("0.0", CultureInfo.InvariantCulture)));
            }

            if (sample.CadenceRpm is { } cadence)
            {
                trackpoint.Add(new XElement(Tcx + "Cadence", cadence));
            }

            if (sample.ScaledWatts is { } watts)
            {
                trackpoint.Add(new XElement(Tcx + "Extensions",
                    new XElement(Tpx + "TPX",
                        new XElement(Tpx + "Watts", decimal.ToInt32(decimal.Round(watts, 0))))));
            }
            trackpoints.Add(trackpoint);
            previousActiveTime = sample.ActiveTime;
        }

        var duration = Math.Max(0, samples[^1].ActiveTime.TotalSeconds);
        var totalDistance = latestMeasuredDistance ?? estimatedDistance;
        var document = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(Tcx + "TrainingCenterDatabase",
                new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
                new XAttribute(XNamespace.Xmlns + "ns3", Tpx),
                new XAttribute(Xsi + "schemaLocation",
                    "http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2 " +
                    "http://www.garmin.com/xmlschemas/TrainingCenterDatabasev2.xsd"),
                new XElement(Tcx + "Activities",
                    new XElement(Tcx + "Activity",
                        new XAttribute("Sport", "Biking"),
                        new XElement(Tcx + "Id", FormatTimestamp(start)),
                        new XElement(Tcx + "Lap",
                            new XAttribute("StartTime", FormatTimestamp(start)),
                            new XElement(Tcx + "TotalTimeSeconds", duration.ToString("0.0", CultureInfo.InvariantCulture)),
                            new XElement(Tcx + "DistanceMeters", totalDistance.ToString("0.0", CultureInfo.InvariantCulture)),
                            new XElement(Tcx + "Intensity", "Active"),
                            new XElement(Tcx + "TriggerMethod", "Manual"),
                            new XElement(Tcx + "Track", trackpoints))))));

        return document;
    }

    private static string FormatTimestamp(DateTimeOffset timestamp) =>
        timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
