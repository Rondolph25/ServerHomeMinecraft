package org.serverhome.telemetry;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.time.Instant;
import java.util.*;
import java.util.function.Consumer;
import java.util.function.LongSupplier;

/** Tick accumulator. Public methods are synchronized so that Folia region threads can call observe() concurrently; tick() is the single-threaded path used by the other loaders. */
public final class Collector {
    private static final long INTERVAL = 2_000_000_000L, GRACE = 10_000_000_000L;
    private static final int MAX_PLAYERS = 4096, MAX_IDENTITIES = 65536, MAX_BYTES = 2 * 1024 * 1024;
    private final Map<UUID, State> states = new HashMap<>();
    private final Map<UUID, Long> sequences = new HashMap<>();
    private final UUID session = UUID.randomUUID();
    private final Path file;
    private final String source;
    private final Consumer<String> logger;
    private final LongSupplier monotonicClock;
    private long nextWrite;
    private boolean failed;

    /** airborne: no collidable or supporting block under the player (server-side check); advanced: the adapter supplies airborne and hit geometry. */
    public record Observation(UUID id, String name, String world, double x, double y, double z,
                              boolean gliding, boolean exempt, String context,
                              boolean movementAvailable, boolean combatAvailable, boolean elytraAvailable,
                              boolean airborne, boolean advanced) {
        public Observation(UUID id, String name, String world, double x, double y, double z,
                           boolean gliding, boolean exempt, String context,
                           boolean movementAvailable, boolean combatAvailable, boolean elytraAvailable) {
            this(id, name, world, x, y, z, gliding, exempt, context, movementAvailable, combatAvailable, elytraAvailable, false, false);
        }
    }
    private static final class State {
        long start, graceUntil, ticks, hits, totalTicks, lastHitTick = -1, hoverRun, hoverMax, gapCount, offAxis;
        double x, y, z, horizontal, spatial, gapSum, gapSumSq, maxReach;
        String world, name, context = "";
        boolean initialized, gliding, allGliding = true, exempt, movementAvailable = true,
                combatAvailable = true, elytraAvailable = true, advancedAvailable = true;
    }
    public Collector(Path serverRoot, String source, Consumer<String> logger) {
        this(serverRoot, source, logger, System::nanoTime);
    }
    Collector(Path serverRoot, String source, Consumer<String> logger, LongSupplier monotonicClock) {
        this.file = serverRoot.resolve("serverhome-anticheat").resolve("snapshot.json");
        this.source = source; this.logger = logger; this.monotonicClock = Objects.requireNonNull(monotonicClock);
        try { Files.deleteIfExists(file); } catch (IOException e) { logger.accept("Cannot remove old telemetry snapshot: " + e); }
    }
    public synchronized void grace(UUID id) {
        State state = states.get(id);
        if (state != null) { state.graceUntil = monotonicClock.getAsLong() + GRACE; state.initialized = false; state.exempt = true; state.context = "event-grace"; state.hoverRun = 0; }
    }
    public void hit(UUID id) { hit(id, Double.NaN, Double.NaN); }
    /** reach: blocks from the attacker's eyes to the victim's hitbox; angleDegrees: angle between the attacker's view and the victim's hitbox centre. */
    public synchronized void hit(UUID id, double reach, double angleDegrees) {
        State s = states.get(id);
        if (s == null) return;
        s.hits++;
        if (s.lastHitTick >= 0) {
            long gap = s.totalTicks - s.lastHitTick;
            if (gap > 0 && gap <= 40) { s.gapCount++; s.gapSum += gap; s.gapSumSq += (double) gap * gap; }
        }
        s.lastHitTick = s.totalTicks;
        if (Double.isFinite(reach) && reach > s.maxReach) s.maxReach = reach;
        if (Double.isFinite(angleDegrees) && angleDegrees > 90) s.offAxis++;
    }
    public synchronized void tick(Collection<Observation> observations) {
        long now = monotonicClock.getAsLong();
        if (nextWrite == 0) nextWrite = now + INTERVAL;
        if (observations.size() > MAX_PLAYERS) { reject("Too many online players for telemetry"); return; }
        List<UUID> online = new ArrayList<>(observations.size());
        for (Observation o : observations) {
            online.add(o.id());
            if (!record(o, now)) return;
        }
        publish(online, now);
    }
    /** Folia path: called from the thread that owns the player's region, once per tick of that player. */
    public synchronized void observe(Observation o) {
        long now = monotonicClock.getAsLong();
        if (nextWrite == 0) nextWrite = now + INTERVAL;
        record(o, now);
    }
    /** Folia path: called periodically with the currently online players; writes the snapshot when the interval elapsed. */
    public synchronized void publish(Collection<UUID> online) {
        long now = monotonicClock.getAsLong();
        if (nextWrite == 0) nextWrite = now + INTERVAL;
        if (online.size() > MAX_PLAYERS) { reject("Too many online players for telemetry"); return; }
        publish(online, now);
    }
    private boolean record(Observation o, long now) {
        {
            if (!sequences.containsKey(o.id())) {
                if (sequences.size() >= MAX_IDENTITIES) { reject("Telemetry identity limit reached"); return false; }
                sequences.put(o.id(), 0L);
            }
            State s = states.computeIfAbsent(o.id(), id -> { State n = new State(); n.start = now; n.graceUntil = now + GRACE; return n; });
            s.name = o.name(); s.ticks++; s.totalTicks++;
            s.movementAvailable &= o.movementAvailable() && !o.gliding() && (!s.initialized || !s.gliding);
            s.combatAvailable &= o.combatAvailable();
            s.elytraAvailable &= o.elytraAvailable() && o.gliding() && s.initialized && s.gliding;
            s.advancedAvailable &= o.advanced();
            if (s.initialized && Objects.equals(s.world, o.world())) {
                double dx = o.x() - s.x, dy = o.y() - s.y, dz = o.z() - s.z;
                double h = Math.hypot(dx, dz), d = Math.hypot(h, dy);
                if (!Double.isFinite(d) || d > 4) { s.graceUntil = now + GRACE; s.exempt = true; s.context = "movement-discontinuity"; s.hoverRun = 0; }
                else {
                    s.horizontal += h; s.spatial += d;
                    // Airborne without falling: a jump lasts about 7 such ticks, sustained flight much longer.
                    if (o.airborne() && !o.exempt() && !o.gliding() && dy > -0.03) { s.hoverRun++; s.hoverMax = Math.max(s.hoverMax, s.hoverRun); }
                    else s.hoverRun = 0;
                }
            } else {
                s.hoverRun = 0;
                if (s.initialized) { s.graceUntil = now + GRACE; s.exempt = true; s.context = "world-change"; }
            }
            s.x = o.x(); s.y = o.y(); s.z = o.z(); s.world = o.world(); s.initialized = true;
            s.allGliding &= o.gliding(); s.gliding = o.gliding();
            if (o.exempt()) { s.exempt = true; s.context = o.context(); }
            if (now < s.graceUntil) { s.exempt = true; if (s.context.isEmpty()) s.context = "grace"; }
        }
        return true;
    }
    private void publish(Collection<UUID> onlineIds, long now) {
        Set<UUID> online = new HashSet<>(onlineIds);
        states.keySet().retainAll(online);
        if (now < nextWrite) return;
        for (State s : states.values()) {
            if (now - s.start < 100_000_000L) return;
        }
        nextWrite = now + INTERVAL;
        for (State s : states.values()) {
            if (now - s.start > 15_000_000_000L) {
                for (State reset : states.values()) resetInterval(reset, now);
                reject("Telemetry interval exceeded 15 seconds"); return;
            }
        }
        String captured = Instant.now().toString();
        StringBuilder json = new StringBuilder(1024);
        json.append("{\"schema\":1,\"source\":"); quote(json, source);
        json.append(",\"generatedUtc\":"); quote(json, captured);
        json.append(",\"session\":"); quote(json, session.toString()); json.append(",\"players\":[");
        boolean first = true;
        for (UUID id : onlineIds) {
            State s = states.get(id); if (s == null) continue;
            if (!first) json.append(','); first = false;
            double seconds = Math.max(1, now - s.start) / 1_000_000_000.0;
            long sequence = sequences.merge(id, 1L, Long::sum);
            json.append("{\"uuid\":"); quote(json, id.toString()); json.append(",\"name\":"); quote(json, s.name);
            json.append(",\"capturedUtc\":"); quote(json, captured);
            json.append(",\"sequence\":").append(sequence).append(",\"seconds\":").append(seconds)
                .append(",\"ticks\":").append(s.ticks).append(",\"horizontalSpeed\":").append(s.horizontal / seconds)
                .append(",\"elytraSpeed\":").append(s.allGliding ? s.spatial / seconds : 0)
                .append(",\"hitsPerSecond\":").append(s.hits / seconds)
                .append(",\"exempt\":").append(s.exempt).append(",\"context\":"); quote(json, s.context);
            json.append(",\"movementAvailable\":").append(s.movementAvailable)
                .append(",\"combatAvailable\":").append(s.combatAvailable)
                .append(",\"elytraAvailable\":").append(s.elytraAvailable)
                .append(",\"advancedAvailable\":").append(s.advancedAvailable)
                .append(",\"hoverTicks\":").append(s.hoverMax)
                .append(",\"maxReach\":").append(s.maxReach)
                .append(",\"offAxisHits\":").append(s.offAxis)
                .append(",\"hitGapCount\":").append(s.gapCount)
                .append(",\"hitGapMean\":").append(s.gapCount > 0 ? s.gapSum / s.gapCount : 0)
                .append(",\"hitGapStd\":").append(s.gapCount > 0 ? Math.sqrt(Math.max(0, s.gapSumSq / s.gapCount - Math.pow(s.gapSum / s.gapCount, 2))) : 0)
                .append('}');
            resetInterval(s, now);
        }
        json.append("]}");
        byte[] bytes = json.toString().getBytes(StandardCharsets.UTF_8);
        if (bytes.length > MAX_BYTES) { reject("Telemetry snapshot exceeds 2 MiB"); return; }
        Path temp = file.resolveSibling("snapshot.json.tmp");
        try {
            Files.createDirectories(file.getParent()); Files.write(temp, bytes);
            try { Files.move(temp, file, StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING); }
            catch (AtomicMoveNotSupportedException e) { logger.accept("Atomic telemetry replacement unavailable; using non-atomic replacement"); Files.move(temp, file, StandardCopyOption.REPLACE_EXISTING); }
            failed = false;
        } catch (IOException e) { reject("Telemetry write failed: " + e); try { Files.deleteIfExists(temp); } catch (IOException ignored) {} }
    }
    private static void resetInterval(State s, long now) {
        s.start = now; s.ticks = s.hits = 0; s.horizontal = s.spatial = 0; s.allGliding = s.gliding;
        s.exempt = false; s.context = ""; s.movementAvailable = s.combatAvailable = s.elytraAvailable = true;
        s.advancedAvailable = true; s.hoverMax = 0; s.offAxis = s.gapCount = 0; s.gapSum = s.gapSumSq = s.maxReach = 0;
    }
    public synchronized void close() {
        try { Files.deleteIfExists(file); } catch (IOException e) { logger.accept("Cannot remove telemetry snapshot on shutdown: " + e); }
    }
    private void reject(String reason) {
        if (!failed) logger.accept(reason); failed = true;
        try { Files.deleteIfExists(file); } catch (IOException e) { logger.accept("Cannot remove stale telemetry snapshot: " + e); }
    }
    private static void quote(StringBuilder b, String value) {
        b.append('"');
        for (int i = 0; i < value.length(); i++) {
            char c = value.charAt(i);
            switch (c) {
                case '"' -> b.append("\\\""); case '\\' -> b.append("\\\\");
                case '\b' -> b.append("\\b"); case '\f' -> b.append("\\f");
                case '\n' -> b.append("\\n"); case '\r' -> b.append("\\r"); case '\t' -> b.append("\\t");
                default -> { if (c < 32 || Character.isSurrogate(c)) b.append(String.format("\\u%04x", (int)c)); else b.append(c); }
            }
        }
        b.append('"');
    }
}
