namespace Yaat.Sim;

/// <summary>
/// Per-room state machine that issues reported METARs from the continuously-simulated weather:
/// a routine METAR for every station once per hour at <see cref="RoutineObservationMinute"/>, and
/// a SPECI for a station whenever its conditions change significantly (see <see cref="SpeciCriteria"/>)
/// since that station's last issued report. Conditions are sampled and frozen at issuance, so the
/// reported string holds steady between issuances (a realistic observation lag); operational logic
/// must keep using the continuous weather, never these reports. The observation clock is the session
/// start plus elapsed sim time, so the :53 grid is a function of sim time — a room returning to live
/// resumes the grid the live room was on.
/// </summary>
public sealed class MetarIssuer
{
    public const int RoutineObservationMinute = 53;

    private readonly DateTime _sessionStartUtc;
    private readonly List<string> _stationOrder = [];
    private readonly Dictionary<string, StationReport> _stations = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastRoutineInstantUtc;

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
        DateTime observationUtc = sessionStartUtc.AddSeconds(elapsedSeconds);

        // The most recent routine instant counts as already issued so construction never re-stamps
        // every station at the upcoming :53 twice. A routine that fell inside this session was issued
        // by the session being rebuilt, so it is composed here (an issuer rebuilt after a rewind
        // resumes the grid rather than reverting to the loaded string); one from before the session
        // started was never issued here, and the loaded report stands.
        DateTime routineInstant = MostRecentRoutineInstant(observationUtc);
        bool carriesRoutine = routineInstant >= sessionStartUtc;

        ObservedWind? obs = WindObservation.Observe(weather, elapsedSeconds);
        foreach (string raw in weather.Metars)
        {
            MetarParser.ParsedMetar? parsed = MetarParser.Parse(raw);
            if (parsed is null || _stations.ContainsKey(parsed.StationId))
            {
                continue;
            }

            string baseMetar = raw.Trim();
            ReportedConditions conditions = Sample(parsed.StationId, weather, stationLocator, obs, elapsedSeconds, observationUtc);
            _stationOrder.Add(parsed.StationId);
            _stations[parsed.StationId] = new StationReport(
                carriesRoutine ? MetarComposer.Compose(baseMetar, conditions, routineInstant, isSpeci: false) : baseMetar,
                conditions,
                carriesRoutine ? routineInstant : observationUtc
            );
        }

        _lastRoutineInstantUtc = routineInstant;
    }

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

        // The surface-wind observation is station-independent (one ARTCC-wide surface
        // layer) — observe once per tick, not once per station. The two look-back
        // observations bound the SPECI wind criteria in time (a shift/squall must happen
        // within its window, not merely since a report that may be an hour old); the
        // field is a pure function of elapsed time, so past sampling is free.
        ObservedWind? obsNow = WindObservation.Observe(weather, elapsedSeconds);
        ObservedWind? obsShiftBaseline = WindObservation.Observe(weather, elapsedSeconds - SpeciCriteria.WindShiftWindowSeconds);
        ObservedWind? obsSquallBaseline = WindObservation.Observe(weather, elapsedSeconds - SpeciCriteria.SquallWindowSeconds);

        bool changed = false;
        foreach (string id in _stationOrder)
        {
            StationReport state = _stations[id];
            ReportedConditions current = Sample(id, weather, stationLocator, obsNow, elapsedSeconds, observationUtc);

            bool isSpeci = !routineDue && SpeciCriteria.IsSpeciWorthy(state.LastIssued, current, obsNow, obsShiftBaseline, obsSquallBaseline);
            if (!routineDue && !isSpeci)
            {
                continue;
            }

            string baseMetar = FindBaseMetar(weather, id) ?? state.CurrentReport;
            string report = MetarComposer.Compose(baseMetar, current, observationUtc, isSpeci);
            _stations[id] = state with { CurrentReport = report, LastIssued = current, LastIssuedUtc = observationUtc };
            changed = true;
        }

        if (routineDue)
        {
            _lastRoutineInstantUtc = routineInstant;
        }

        return changed;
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

    private static ReportedConditions Sample(
        string stationId,
        WeatherProfile weather,
        Func<string, (double Lat, double Lon)?> stationLocator,
        ObservedWind? obs,
        double elapsedSeconds,
        DateTime observationUtc
    )
    {
        MetarParser.ParsedMetar? parsed = weather.GetWeatherForAirport(stationId);
        ReportedConditions wind = SampleWind(stationId, weather, parsed, stationLocator, obs, elapsedSeconds, observationUtc);

        return wind with
        {
            VisibilityStatuteMiles = parsed?.VisibilityStatuteMiles,
            Layers = parsed?.Layers ?? [],
            CeilingFeetAgl = parsed?.CeilingFeetAgl,
            AltimeterInHg = parsed?.AltimeterInHg,
            Precipitation = !string.IsNullOrWhiteSpace(weather.Precipitation),
        };
    }

    private static ReportedConditions SampleWind(
        string stationId,
        WeatherProfile weather,
        MetarParser.ParsedMetar? parsed,
        Func<string, (double Lat, double Lon)?> stationLocator,
        ObservedWind? observation,
        double elapsedSeconds,
        DateTime observationUtc
    )
    {
        // The mean and peak come from observing the simulated field (2-min means, 10-min
        // peak/lull at phase 0), reported true (see ReportedTrue). The envelope groups
        // (gust value, dddVddd arc, VRB) code from the authored layer amplitudes: bounded
        // noise's true envelope IS the authored arc, which a finite sample only ever
        // under-estimates. Fall back to the base METAR's own (already-true) wind for
        // text-only weather.
        if (observation is { } obs)
        {
            double ToTrue(double layerDeg) => ReportedTrue(layerDeg, stationId, weather, stationLocator);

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
            WindLayer surface = weather.WindLayers[0];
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
                    PeakWindUtc = observationUtc.AddSeconds(obs.PeakElapsedSeconds - elapsedSeconds),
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

    private sealed record StationReport(string CurrentReport, ReportedConditions LastIssued, DateTime LastIssuedUtc);
}
