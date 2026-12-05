using System;
using System.Linq;

namespace musicApp.Visualizer;

/// <summary>
/// What the music is doing right now, in the terms motion is cued by: the beat clock and bar, separate hits for kick,
/// snare and hats, bass, mid and treble energy measured against their own recent average (1 = usual, so a quiet and a
/// loud song move alike), how loud this passage is for the song, jumps between sections, and the tension of a
/// build-up and its release when the kick and bass come back (the drop). Reads the analyzer's raw band levels. No
/// WPF: the test project links it.
/// </summary>
public sealed class MusicSense
{
    public const int BeatsPerBar = 4;

    private const float FloorDb = -60f; // quieter overall counts as silence
    private const float BandRangeDb = 50f; // bands further under the loudest are treated as this far under
    private const float JitterDb = 1f; // smaller rises are frame-to-frame wobble, not onsets (more frames, more wobble)
    private const float MaxRiseDb = 20f; // one band's rise per frame counts at most this much toward the beat curve
    private const float RangeDb = 18f; // this far under the song's recent peak counts as fully quiet
    private const float PeakFallDbPerSecond = 0.3f;
    private const float QuietDb = -28f; // an average level this low is quiet for any recording, this high loud
    private const float LoudDb = -12f;
    private const float AbsoluteShare = 0.4f; // how much the plain level counts in Loud, so a soft song stays softer
    private const float SectionJumpDb = 6f; // the level this far off its slow average: the song moved on
    private const float JumpRestSeconds = 2f; // after a jump, the level settles this long before another counts
    private const float FastSeconds = 0.5f;
    private const float SlowSeconds = 6f;
    private const float UsualSeconds = 4f; // band energy is compared with its own average over about this long
    private const float EnergyRelease = 0.15f; // band energies fall back this fast after a peak (time constant)
    private const float MaxEnergy = 4f; // band energy against its usual level is capped here
    private const float HitRelease = 0.18f; // hit envelopes fall back this fast
    private static readonly float SilentPower = Power(FloorDb); // a band's usual level never goes under
    private const float RateSeconds = 4f;
    private const float SureBeat = 0.5f; // beat confidence from which hits are placed in the bar
    private const float BackbeatWindow = 0.2f; // share of a beat either side of it that a snare may land and count
    private const float DownbeatMemory = 0.99f; // kicks fade from the downbeat count over ~100 kicks
    private const float DownbeatMargin = 1.3f; // another beat must lead by this much to become the downbeat
    // A build-up: the music keeps going (bright, busy) while the kick and bass hold back. Tension climbs over a few
    // bars and is released by the kick and bass returning hard.
    private const float BuildSeconds = 8f; // tension climbs from 0 to 1 in this long
    private const float SettleSeconds = 1.5f; // and sinks back this fast when the build-up stops
    private const float HeldBackBass = 0.6f; // bass under this share of the song's level is holding back,
    private const float KeptTreble = 0.8f; // while the treble keeps at least this share of its level
    private const float SongSeconds = 20f; // how far back "the song's level" reaches
    private const float DropBass = 1.4f; // bass this far over its usual level on a kick is the drop
    private const float DropTension = 0.35f; // a release needs at least this much tension first
    private const float DropRestSeconds = 8f; // after a drop the song's bass reference catches up before a new build
    private const float TrendSeconds = 1.5f;
    private const float CalmHitRate = 1f; // hits per second: this few is calm, three more is all-out busy
    private const float BusyHitRange = 3f;

    // Frequency ranges, Hz. Snare is its body plus its crack, hats are the top.
    private static readonly (float Low, float High)[] KickRange = { (35f, 120f) };
    private static readonly (float Low, float High)[] SnareRange = { (160f, 350f), (1500f, 5000f) };
    private static readonly (float Low, float High)[] HatRange = { (7000f, 16000f) };
    private static readonly (float Low, float High)[] BassRange = { (30f, 250f) };
    private static readonly (float Low, float High)[] MidRange = { (250f, 4000f) };
    private static readonly (float Low, float High)[] TrebleRange = { (4000f, 16000f) };

    private readonly BeatTracker _beat = new();
    private readonly Voice _kick, _snare, _hat;
    private readonly Band _bass, _mid, _treble;
    private readonly float[] _previousDb;
    private readonly float[] _downbeatWeight = new float[BeatsPerBar]; // kick strength seen on each beat of the bar
    // Level averages are kept as power, so the gaps between hits do not drag a passage's level down the way an
    // average of dB values would.
    private float _fastPower, _slowPower, _peakDb, _rate, _sinceJump = JumpRestSeconds;
    private float _sinceDrop = DropRestSeconds;
    private long _lastBeat;
    private int _downbeat;
    private bool _started;

    public MusicSense(ReadOnlySpan<float> bandCenterHz)
    {
        var centers = bandCenterHz.ToArray();
        _previousDb = new float[centers.Length];
        Array.Fill(_previousDb, FloorDb);
        _kick = new Voice(Mask(centers, KickRange), 6f, 0.2f);
        _snare = new Voice(Mask(centers, SnareRange), 4f, 0.2f);
        _hat = new Voice(Mask(centers, HatRange), 4f, 0.08f);
        _bass = new Band(Mask(centers, BassRange));
        _mid = new Band(Mask(centers, MidRange));
        _treble = new Band(Mask(centers, TrebleRange));
    }

    public float Bpm => _beat.Bpm;
    public float BeatPhase => _beat.Phase;
    public long Beat => _beat.Beat;
    public float BeatConfidence => _beat.Confidence;

    /// <summary>True on the frame a new beat starts.</summary>
    public bool OnBeat { get; private set; }

    /// <summary>Beats so far with the fraction (whole on each beat), and bars so far (whole on each downbeat).</summary>
    public double Beats => _beat.Beats;
    public double Bars => (_beat.Beats - _downbeat) / BeatsPerBar;

    /// <summary>Which beat of the bar this is, 0 = the downbeat (the one where kicks land most).</summary>
    public int BeatInBar => (int)(((_beat.Beat - _downbeat) % BeatsPerBar + BeatsPerBar) % BeatsPerBar);

    /// <summary>0 on the downbeat, rising through the bar to 1.</summary>
    public float BarPhase => (BeatInBar + _beat.Phase) / BeatsPerBar;

    /// <summary>Strength of a hit this frame (0 for none, 3 or more for a hit: its jump over the usual one), and a
    /// 0..1 envelope that jumps up on a hit and falls back.</summary>
    public float Kick => _kick.Hit;
    public float Snare => _snare.Hit;
    public float Hat => _hat.Hit;
    public float KickEnvelope => _kick.Envelope;

    /// <summary>A snare on the backbeat (beats 2 and 4) when the beat is clear, any snare when it is not: the hit
    /// that answers the kick. Strength this frame (0 for none) and an envelope like the others.</summary>
    public float Backbeat { get; private set; }
    public float BackbeatEnvelope { get; private set; }
    public float SnareEnvelope => _snare.Envelope;
    public float HatEnvelope => _hat.Envelope;

    /// <summary>Energy against its own recent average: 1 usual, above 1 louder than usual. Rises at once and falls
    /// back over <see cref="EnergyRelease"/>.</summary>
    public float Bass => _bass.Value;
    public float Mid => _mid.Value;
    public float Treble => _treble.Value;

    /// <summary>0 (quiet) to 1 (as loud as the song gets), following the music within half a second; mostly measured
    /// against the song's own peak, partly against plain loudness.</summary>
    public float Loud => (1f - AbsoluteShare) * Relative(FastDb) + AbsoluteShare * Absolute(FastDb);

    /// <summary>True on the frame the level jumps 6 dB or more away from its slow average; Rising tells which way.
    /// The slow average then takes the new level, and the next jump waits at least 2 s.</summary>
    public bool Jump { get; private set; }

    public bool Rising { get; private set; }

    /// <summary>0..1: how far into a build-up the music is (kick and bass held back while the rest keeps going).</summary>
    public float Tension { get; private set; }

    /// <summary>True on the frame a build-up is released: a kick with the bass back well over its usual level.</summary>
    public bool Drop { get; private set; }

    /// <summary>0 (quiet, sparse) to 1 (loud, busy): how lively the last several seconds were.</summary>
    public float Energy =>
        0.3f * Relative(SlowDb) + 0.3f * Absolute(SlowDb) +
        0.4f * Math.Clamp((_rate - CalmHitRate) / BusyHitRange, 0f, 1f);

    /// <summary>Reads one analyzer update.</summary>
    /// <param name="bandDb">The analyzer's band levels, dB, before auto-gain.</param>
    /// <param name="levelDb">The analyzer's overall level, dB.</param>
    public void Update(float dt, ReadOnlySpan<float> bandDb, float levelDb)
    {
        dt = Math.Max(0f, dt);
        levelDb = Math.Max(FloorDb, levelDb);
        if (!_started)
            (_fastPower, _slowPower, _peakDb, _started) = (Power(levelDb), Power(levelDb), levelDb, true);

        // Onset curve: how much each band rose since last frame, in dB, ignoring bands lost under the loudest.
        float loudest = FloorDb;
        foreach (float db in bandDb)
            loudest = Math.Max(loudest, db);
        float novelty = 0f;
        for (int b = 0; b < bandDb.Length; b++)
        {
            float db = Math.Max(bandDb[b], loudest - BandRangeDb);
            float rise = Math.Clamp(db - _previousDb[b] - JitterDb, 0f, MaxRiseDb);
            novelty += rise;
            _kick.Add(b, db);
            _snare.Add(b, db);
            _hat.Add(b, db);
            _bass.Add(b, db);
            _mid.Add(b, db);
            _treble.Add(b, db);
            _previousDb[b] = db;
        }
        _beat.Update(dt, novelty / bandDb.Length);
        _kick.Update(dt);
        _snare.Update(dt);
        _hat.Update(dt);
        _bass.Update(dt);
        _mid.Update(dt);
        _treble.Update(dt);

        bool nearBeat = _beat.Phase is < BackbeatWindow or > 1f - BackbeatWindow;
        int beatInBar = _beat.Phase > 0.5f ? (BeatInBar + 1) % BeatsPerBar : BeatInBar;
        Backbeat = _snare.Hit > 0f && (_beat.Confidence < SureBeat || (nearBeat && beatInBar % 2 == 1)) ? _snare.Hit : 0f;
        BackbeatEnvelope *= MathF.Exp(-dt / HitRelease);
        if (Backbeat > 0f)
            BackbeatEnvelope = Math.Max(BackbeatEnvelope, _snare.Envelope);

        OnBeat = _beat.Beat != _lastBeat;
        _lastBeat = _beat.Beat;
        // Downbeat: the beat of the bar where kicks have landed hardest over the last bars. It only moves when
        // another beat clearly wins, since kicks on every beat would otherwise move it every beat.
        int slot = (int)(((_beat.Beat % BeatsPerBar) + BeatsPerBar) % BeatsPerBar);
        if (_kick.Hit > 0f && _beat.Phase is < 0.2f or > 0.8f)
        {
            int at = _beat.Phase > 0.8f ? (slot + 1) % BeatsPerBar : slot;
            for (int i = 0; i < BeatsPerBar; i++)
                _downbeatWeight[i] *= DownbeatMemory;
            _downbeatWeight[at] += _kick.Hit;
            int best = Array.IndexOf(_downbeatWeight, _downbeatWeight.Max());
            if (_downbeatWeight[best] > DownbeatMargin * _downbeatWeight[_downbeat])
                _downbeat = best;
        }

        float power = Power(levelDb);
        _fastPower += (power - _fastPower) * Ease(dt, FastSeconds);
        _slowPower += (power - _slowPower) * Ease(dt, SlowSeconds);
        _peakDb = Math.Max(FastDb, _peakDb - PeakFallDbPerSecond * dt);
        bool hit = _kick.Hit > 0f || _snare.Hit > 0f;
        _rate = _rate * MathF.Exp(-dt / RateSeconds) + (hit ? 1f / RateSeconds : 0f);
        _sinceJump += dt;
        Jump = _sinceJump >= JumpRestSeconds && MathF.Abs(FastDb - SlowDb) >= SectionJumpDb;
        Rising = FastDb > SlowDb;
        if (Jump)
            (_slowPower, _sinceJump) = (_fastPower, 0f);

        Drop = Tension >= DropTension && _kick.Hit > 0f && _bass.Value >= DropBass;
        _sinceDrop = Drop ? 0f : _sinceDrop + dt;
        bool building = _sinceDrop >= DropRestSeconds && _bass.Trend < HeldBackBass && _treble.Trend >= KeptTreble &&
                        Loud > 0.35f;
        Tension = Drop ? 0f
            : building ? Math.Min(1f, Tension + dt / BuildSeconds)
            : Tension * MathF.Exp(-dt / SettleSeconds);
    }

    private float FastDb => Db(_fastPower);
    private float SlowDb => Db(_slowPower);

    private float Relative(float db) => Math.Clamp(1f + (db - _peakDb) / RangeDb, 0f, 1f);

    private static float Absolute(float db) => Math.Clamp((db - QuietDb) / (LoudDb - QuietDb), 0f, 1f);

    private static float Power(float db) => MathF.Pow(10f, db / 10f);

    private static float Db(float power) => 10f * MathF.Log10(power + 1e-12f);

    private static float Ease(float dt, float seconds) => 1f - MathF.Exp(-dt / seconds);

    private static bool[] Mask(float[] centers, (float Low, float High)[] ranges) =>
        Array.ConvertAll(centers, hz => Array.Exists(ranges, r => hz >= r.Low && hz <= r.High));

    // One instrument's hits: its bands' summed power jumping well above its lowest point of the last 50 ms, by more
    // than an absolute minimum and by several times its usual jump. Measured on the instrument's own power, so a
    // bass line under a kick or a cymbal wash under a snare does not trigger it.
    private sealed class Voice(bool[] bands, float minRiseDb, float cooldownSeconds)
    {
        private const float RiseWindow = 0.05f;
        private const float Threshold = 3f; // times the usual jump
        private const float UsualSeconds = 1.5f;
        private const int History = 16;

        private readonly float[] _db = new float[History];
        private readonly float[] _age = new float[History];
        private float _power, _usual = 1f, _cooldown;
        private int _head;

        public float Hit { get; private set; }
        public float Envelope { get; private set; }

        public void Add(int band, float db)
        {
            if (bands[band])
                _power += MathF.Pow(10f, db / 10f);
        }

        public void Update(float dt)
        {
            float db = 10f * MathF.Log10(_power + 1e-12f);
            _power = 0f;
            float lowest = db;
            for (int i = 0; i < History; i++)
            {
                _age[i] += dt;
                if (_age[i] <= RiseWindow)
                    lowest = Math.Min(lowest, _db[i]);
            }
            _head = (_head + 1) % History;
            (_db[_head], _age[_head]) = (db, 0f);

            float rise = db - lowest;
            _cooldown -= dt;
            Hit = _cooldown <= 0f && rise >= minRiseDb && rise >= Threshold * _usual ? rise / _usual : 0f;
            if (Hit > 0f)
                _cooldown = cooldownSeconds;
            _usual += (Math.Max(0f, rise) - _usual) * Ease(dt, UsualSeconds);
            _usual = Math.Max(_usual, 0.5f);

            Envelope *= MathF.Exp(-dt / HitRelease);
            if (Hit > 0f)
                Envelope = Math.Max(Envelope, Math.Clamp(rise / (3f * minRiseDb), 0.35f, 1f));
        }
    }

    // One range's energy against its own usual level.
    private sealed class Band(bool[] bands)
    {
        private float _power, _usual = -1f, _long = -1f;

        public float Value { get; private set; } = 1f;

        /// <summary>Energy against the song's level over the last ~20 s, smoothed over ~1.5 s: below 1 while a
        /// section holds this range back, which a 4 s average would soon get used to.</summary>
        public float Trend { get; private set; } = 1f;

        public void Add(int band, float db)
        {
            if (bands[band])
                _power += MathF.Pow(10f, db / 10f);
        }

        public void Update(float dt)
        {
            float power = _power;
            _power = 0f;
            _usual = Math.Max(SilentPower, _usual < 0f ? power : _usual + (power - _usual) * Ease(dt, UsualSeconds));
            // Amplitude ratio (square root of power), so a hit that doubles the bass reads about 1.4, not 2.
            float value = Math.Min(MaxEnergy, MathF.Sqrt(power / _usual));
            Value = value >= Value ? value : value + (Value - value) * MathF.Exp(-dt / EnergyRelease);
            _long = Math.Max(SilentPower, _long < 0f ? power : _long + (power - _long) * Ease(dt, SongSeconds));
            Trend += (Math.Min(MaxEnergy, MathF.Sqrt(power / _long)) - Trend) * Ease(dt, TrendSeconds);
        }
    }
}
