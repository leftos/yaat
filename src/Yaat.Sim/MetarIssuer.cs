namespace Yaat.Sim;

/// <summary>
/// Per-room state machine that issues reported METARs from the continuously-simulated weather:
/// a routine METAR for every station once per hour at <see cref="RoutineObservationMinute"/>, and
/// a SPECI for a station whenever its conditions change significantly (see <see cref="SpeciCriteria"/>)
/// since that station's last issued report. Conditions are sampled and frozen at issuance, so the
/// reported string holds steady between issuances (a realistic observation lag); operational logic
/// must keep using the continuous weather, never these reports. The observation clock is the session
/// start plus elapsed sim time, so the :53 grid is a function of sim time — a room returning to live
/// resumes the grid the live room was on. Each station of weather that flies its stations' winds
/// (<see cref="WeatherProfile.FliesStationWinds"/>) is observed at its own position; all other weather has one surface wind for
/// every station. Weather that flies its stations' winds holds steady for as long as one profile instance is loaded, so there
/// the issuer observes only when the routine is due or another instance arrives.
/// </summary>
public sealed class MetarIssuer
{
    public const int RoutineObservationMinute = 53;

    private readonly DateTime _sessionStartUtc;
    private readonly List<string> _stationOrder = [];
    private readonly Dictionary<string, StationReport> _stations = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastRoutineInstantUtc;
    private WeatherProfile _lastWeather;

    /// <param name="weather">The loaded weather; its METAR strings seed the station list and baselines.</param>
    /// <param name="sessionStartUtc">
    /// The instant the session clock is anchored to (<see cref="Simulation.SimScenarioState.SessionStartUtc"/>);
    /// the observation clock is this plus elapsed sim time, so the :53 grid is a function of sim time.
    /// </param>
    /// <param name="elapsedSeconds">
    /// Sim time at construction. An issuer built mid-session (a rebuild after a rewind) starts from the
    /// conditions at that second and already carries the routine that fell inside the session, so its
    /// first tick re-issues nothing.
    /// </param>
    /// <param name="stationLocator">Maps a station id to its coordinates for magnetic-variation lookup.</param>
    public MetarIssuer(
        WeatherProfile weather,
        DateTime sessionStartUtc,
        double elapsedSeconds,
        Func<string, (double Lat, double Lon)?> stationLocator
    )
    {
        _sessionStartUtc = sessionStartUtc;
        _lastWeather = weather;
        DateTime observationUtc = sessionStartUtc.AddSeconds(elapsedSeconds);

        // The most recent routine instant counts as already issued so construction never re-stamps
        // every station at the upcoming :53 twice. A routine that fell inside this session was issued
        // by the session being rebuilt, so it is composed here (an issuer rebuilt after a rewind
        // resumes the grid rather than reverting to the loaded string); one from before the session
        // started was never issued here, and the loaded report stands.
        DateTime routineInstant = MostRecentRoutineInstant(observationUtc);
        bool carriesRoutine = routineInstant >= sessionStartUtc;

        Sampling now = SamplingAt(weather, elapsedSeconds);
        var issuance = new Issuance(weather, stationLocator, elapsedSeconds, observationUtc);
        foreach (string raw in weather.Metars)
        {
            MetarParser.ParsedMetar? parsed = MetarParser.Parse(raw);
            if (parsed is null || _stations.ContainsKey(parsed.StationId))
            {
                continue;
            }

            string baseMetar = raw.Trim();
            ReportedConditions conditions = Sample(parsed.StationId, issuance, WindFor(parsed.StationId, now));
            _stationOrder.Add(parsed.StationId);
            _stations[parsed.StationId] = new StationReport(
                carriesRoutine ? MetarComposer.Compose(baseMetar, conditions, routineInstant, isSpeci: false) : baseMetar,
                conditions,
                carriesRoutine ? routineInstant : observationUtc
            );
        }

        _lastRoutineInstantUtc = routineInstant;
    }

    /// <summary>How many times the simulated wind has been observed, a measure of what the issuer's ticks cost.</summary>
    internal int ObservationCount { get; private set; }

    /// <summary>The current reported METAR string per station, in the order they were loaded.</summary>
    public IReadOnlyList<string> Reports
    {
        get
        {
            var reports = new List<string>(_stationOrder.Count);
            foreach (string id in _stationOrder)
            {
                reports.Add(_stations[id].CurrentReport);
            }

            return reports;
        }
    }

    /// <summary>
    /// Advances the observation clock to <paramref name="elapsedSeconds"/> and re-issues any station
    /// that is due (routine at :53, or a SPECI on significant change). Returns true if any report changed.
    /// </summary>
    public bool Tick(double elapsedSeconds, WeatherProfile weather, Func<string, (double Lat, double Lon)?> stationLocator)
    {
        DateTime observationUtc = _sessionStartUtc.AddSeconds(elapsedSeconds);
        DateTime routineInstant = MostRecentRoutineInstant(observationUtc);
        bool routineDue = routineInstant > _lastRoutineInstantUtc;

        WeatherProfile previous = _lastWeather;
        _lastWeather = weather;
        if (weather.FliesStationWinds && (!routineDue) && ReferenceEquals(previous, weather))
        {
            return false;
        }

        // The two look-back observations bound the SPECI wind criteria in time (a shift/squall
        // must happen within its window, not merely since a report that may be an hour old).
        // A profile's station winds do not change in time, so what a station read a window ago
        // is what the profile before this one gave it.
        WeatherProfile earlier = weather.FliesStationWinds ? previous : weather;
        var samplings = new TickSamplings(
            SamplingAt(weather, elapsedSeconds),
            SamplingAt(earlier, elapsedSeconds - SpeciCriteria.WindShiftWindowSeconds),
            SamplingAt(earlier, elapsedSeconds - SpeciCriteria.SquallWindowSeconds)
        );
        var issuance = new Issuance(weather, stationLocator, elapsedSeconds, observationUtc);

        bool changed = false;
        foreach (string id in _stationOrder)
        {
            changed |= IssueIfDue(id, issuance, samplings, routineDue);
        }

        if (routineDue)
        {
            _lastRoutineInstantUtc = routineInstant;
        }

        return changed;
    }

    /// <summary>Re-issues one station's report if the routine is due or its conditions warrant a SPECI; true if it did.</summary>
    private bool IssueIfDue(string stationId, Issuance issuance, TickSamplings samplings, bool routineDue)
    {
        StationReport state = _stations[stationId];
        StationWind wind = WindFor(stationId, samplings.Now);
        ReportedConditions current = Sample(stationId, issuance, wind);

        bool isSpeci =
            !routineDue
            && SpeciCriteria.IsSpeciWorthy(
                state.LastIssued,
                current,
                wind.Observed,
                WindFor(stationId, samplings.ShiftBaseline).Observed,
                WindFor(stationId, samplings.SquallBaseline).Observed
            );
        if (!routineDue && !isSpeci)
        {
            return false;
        }

        string baseMetar = FindBaseMetar(issuance.Weather, stationId) ?? state.CurrentReport;
        string report = MetarComposer.Compose(baseMetar, current, issuance.ObservationUtc, isSpeci);
        _stations[stationId] = state with { CurrentReport = report, LastIssued = current, LastIssuedUtc = issuance.ObservationUtc };
        return true;
    }

    /// <summary>The weather at one second, with the observation every station without a wind of its own shares.</summary>
    private Sampling SamplingAt(WeatherProfile weather, double elapsedSeconds)
    {
        ObservationCount++;
        return new Sampling(weather, elapsedSeconds, WindObservation.Observe(weather, elapsedSeconds));
    }

    /// <summary>
    /// What a station's wind is coded from: its own observation and report in weather that flies its stations' winds, else the
    /// shared surface layer. A station with a wind group that the field does not hold (the navigation data does not place it)
    /// gets neither, and so restates its report.
    /// </summary>
    private StationWind WindFor(string stationId, Sampling sampling)
    {
        WeatherProfile weather = sampling.Weather;
        var shared = new StationWind(sampling.Shared, weather.WindLayers.Count > 0 ? weather.WindLayers[0] : null);
        if (!weather.FliesStationWinds)
        {
            return shared;
        }

        if (weather.ReportingStationNamed(stationId) is { } station)
        {
            ObservationCount++;
            var at = new WindSamplePoint(station.Position, MagneticDeclination.GetDeclination(station.Position));
            return new StationWind(WindObservation.Observe(weather, at, station.ElevationFt, sampling.ElapsedSeconds), station.Wind);
        }

        return weather.GetWeatherForAirport(stationId)?.WindSpeedKts is null ? shared : new StationWind(null, null);
    }

    private static DateTime MostRecentRoutineInstant(DateTime time)
    {
        var thisHour = new DateTime(time.Year, time.Month, time.Day, time.Hour, RoutineObservationMinute, 0, DateTimeKind.Utc);
        return time >= thisHour ? thisHour : thisHour.AddHours(-1);
    }

    private static string? FindBaseMetar(WeatherProfile weather, string stationId)
    {
        foreach (string raw in weather.Metars)
        {
            MetarParser.ParsedMetar? parsed = MetarParser.Parse(raw);
            if (parsed is not null && parsed.StationId.Equals(stationId, StringComparison.OrdinalIgnoreCase))
            {
                return raw.Trim();
            }
        }

        return null;
    }

    private static ReportedConditions Sample(string stationId, Issuance issuance, StationWind stationWind)
    {
        MetarParser.ParsedMetar? parsed = issuance.Weather.GetWeatherForAirport(stationId);
        ReportedConditions wind = SampleWind(stationId, issuance, parsed, stationWind);
        if (issuance.Weather.FliesStationWinds)
        {
            wind = WithReportedArc(wind, parsed);
        }

        return wind with
        {
            VisibilityStatuteMiles = parsed?.VisibilityStatuteMiles,
            Layers = parsed?.Layers ?? [],
            CeilingFeetAgl = parsed?.CeilingFeetAgl,
            AltimeterInHg = parsed?.AltimeterInHg,
            Precipitation = !string.IsNullOrWhiteSpace(issuance.Weather.Precipitation),
        };
    }

    /// <summary>
    /// A coded dddVddd group restated as the station reported it: its arc need not be centred on the mean, which the half-spread
    /// a layer holds cannot say.
    /// </summary>
    private static ReportedConditions WithReportedArc(ReportedConditions wind, MetarParser.ParsedMetar? parsed) =>
        (wind.WindVarFromTrueDeg is not null) && (parsed is { WindVarFromDeg: { } from, WindVarToDeg: { } to })
            ? wind with
            {
                WindVarFromTrueDeg = from,
                WindVarToTrueDeg = to,
            }
            : wind;

    private static ReportedConditions SampleWind(string stationId, Issuance issuance, MetarParser.ParsedMetar? parsed, StationWind stationWind)
    {
        // The mean and peak come from observing the simulated field (2-min means, 10-min
        // peak/lull at phase 0), reported true (see ReportedTrue). The envelope groups
        // (gust value, dddVddd arc, VRB) code from the authored layer amplitudes: bounded
        // noise's true envelope IS the authored arc, which a finite sample only ever
        // under-estimates. Fall back to the base METAR's own (already-true) wind for
        // text-only weather.
        if (stationWind is { Observed: { } obs, Authored: { } surface })
        {
            double ToTrue(double layerDeg) => ReportedTrue(layerDeg, stationId, issuance.Weather, issuance.StationLocator);

            int meanSpeed = (int)Math.Round(obs.MeanSpeedKts, MidpointRounding.AwayFromZero);
            if (obs.MeanSpeedKts < WindObservation.CalmBelowKt)
            {
                return WindOnly(calm: true, dirTrue: 0, speed: meanSpeed, gust: null, variable: false, varFrom: null, varTo: null);
            }

            // The coded groups restate what the layer AUTHORS, never what the physics model
            // derives from it: cross-derivation is defensible for driving turbulence (one
            // intensity, one unknown) but would fabricate METAR groups nobody observed
            // (a gust group from a spread-only wind, a 100°+ arc from a gust-only wind),
            // and the physics amplitude clamp must not rewrite a loaded real report.
            bool layerVariable = surface.Variable ?? false;
            double halfSpread = surface.DirectionVariabilityDeg ?? 0;
            double spread = 2.0 * halfSpread;

            // FMH-1 coding: variation ≥180° (or an authored VRB layer) codes VRB at any
            // speed; ≥60° codes VRB at ≤6 kt and a dddVddd group above 6 kt (extremes
            // clockwise around the authored mean, converted to true like the mean).
            bool variable =
                layerVariable
                || (spread >= WindObservation.VrbForcedSpreadDeg)
                || ((spread >= WindObservation.MinVariableSpreadDeg) && (obs.MeanSpeedKts <= WindObservation.VrbMaxMeanSpeedKt));
            bool hasVarGroup = (!variable) && (spread >= WindObservation.MinVariableSpreadDeg);

            int? gust = null;
            if (surface.Gusts is { } authoredGust && authoredGust >= surface.Speed + WindObservation.MinGustExcessKt)
            {
                gust = (int)Math.Round(authoredGust, MidpointRounding.AwayFromZero);
            }

            ReportedConditions wind = WindOnly(
                calm: false,
                dirTrue: RoundToTen(ToTrue(obs.MeanDirectionDeg)),
                speed: meanSpeed,
                gust: gust,
                variable: variable,
                varFrom: hasVarGroup ? RoundToTen(ToTrue(surface.Direction - halfSpread)) : null,
                varTo: hasVarGroup ? RoundToTen(ToTrue(surface.Direction + halfSpread)) : null
            );

            // PK WND: the value can never undercut the gust group (both derive from the
            // same peak in a real report); the time and direction come from the observed
            // peak sample.
            int peakKt = Math.Max((int)Math.Round(obs.PeakSpeedKts, MidpointRounding.AwayFromZero), gust ?? 0);
            if (peakKt > WindObservation.PeakWindRemarkAboveKt)
            {
                wind = wind with
                {
                    PeakWindKt = peakKt,
                    PeakWindDirTrueDeg = RoundToTen(ToTrue(obs.PeakDirectionDeg)),
                    PeakWindUtc = issuance.ObservationUtc.AddSeconds(obs.PeakElapsedSeconds - issuance.ElapsedSeconds),
                };
            }

            return wind;
        }

        if (parsed?.WindSpeedKts is { } parsedSpeed)
        {
            if (parsed.WindVariable)
            {
                return WindOnly(calm: false, dirTrue: 0, speed: parsedSpeed, gust: parsed.WindGustKts, variable: true, varFrom: null, varTo: null);
            }

            if ((parsedSpeed < WindObservation.CalmBelowKt) || (parsed.WindDirectionDeg is null))
            {
                return WindOnly(calm: true, dirTrue: 0, speed: parsedSpeed, gust: null, variable: false, varFrom: null, varTo: null);
            }

            return WindOnly(
                calm: false,
                dirTrue: RoundToTen(parsed.WindDirectionDeg.Value),
                speed: parsedSpeed,
                gust: parsed.WindGustKts,
                variable: false,
                varFrom: parsed.WindVarFromDeg,
                varTo: parsed.WindVarToDeg
            );
        }

        return WindOnly(calm: true, dirTrue: 0, speed: 0, gust: null, variable: false, varFrom: null, varTo: null);
    }

    /// <summary>
    /// A direction in the wind layers' frame as a METAR reports it, true: as it stands when the layers are true
    /// (<see cref="WeatherProfile.WindDirectionsAreTrue"/>), else turned from magnetic at the station (left as it stands when
    /// the station has no known position).
    /// </summary>
    private static double ReportedTrue(
        double layerDeg,
        string stationId,
        WeatherProfile weather,
        Func<string, (double Lat, double Lon)?> stationLocator
    )
    {
        if (weather.WindDirectionsAreTrue || (stationLocator(stationId) is not { } location))
        {
            return layerDeg;
        }

        return MagneticDeclination.MagneticToTrue(layerDeg, location.Lat, location.Lon);
    }

    private static ReportedConditions WindOnly(bool calm, int dirTrue, int speed, int? gust, bool variable, int? varFrom, int? varTo)
    {
        return new ReportedConditions(
            Calm: calm,
            WindDirTrueDeg: dirTrue,
            WindSpeedKt: speed,
            WindGustKt: gust,
            WindVariable: variable,
            WindVarFromTrueDeg: varFrom,
            WindVarToTrueDeg: varTo,
            PeakWindKt: null,
            PeakWindDirTrueDeg: 0,
            PeakWindUtc: null,
            VisibilityStatuteMiles: null,
            Layers: [],
            CeilingFeetAgl: null,
            AltimeterInHg: null,
            Precipitation: false
        );
    }

    /// <summary>A direction rounded to the nearest 10° and normalized to 010–360: north reports as 360, never 000.</summary>
    public static int RoundToTen(double degrees)
    {
        int rounded = (int)Math.Round(degrees / 10.0, MidpointRounding.AwayFromZero) * 10;
        rounded = ((rounded % 360) + 360) % 360;
        return rounded == 0 ? 360 : rounded;
    }

    private readonly record struct Sampling(WeatherProfile Weather, double ElapsedSeconds, ObservedWind? Shared);

    private readonly record struct StationWind(ObservedWind? Observed, WindLayer? Authored);

    private sealed record TickSamplings(Sampling Now, Sampling ShiftBaseline, Sampling SquallBaseline);

    private sealed record Issuance(
        WeatherProfile Weather,
        Func<string, (double Lat, double Lon)?> StationLocator,
        double ElapsedSeconds,
        DateTime ObservationUtc
    );

    private sealed record StationReport(string CurrentReport, ReportedConditions LastIssued, DateTime LastIssuedUtc);
}
