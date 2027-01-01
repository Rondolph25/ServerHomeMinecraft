package org.serverhome.telemetry;
import java.nio.file.*;
import java.util.*;

public final class CollectorSmokeTest {
    private static final UUID ID = UUID.fromString("5d1f1b1a-1e1f-4431-9988-112233445566");
    private static Collector.Observation observation(double x, boolean flying) {
        return new Collector.Observation(ID, "TestPlayer", "world", x, 64, 0, flying, false, "", true, true, true);
    }
    private static void require(boolean value, String message) { if (!value) throw new AssertionError(message); }
    public static void main(String[] args) throws Exception {
        Path root = Path.of(args[0]); Files.createDirectories(root);
        var logs = new ArrayList<String>();
        var collector = new Collector(root, "test", logs::add);
        Path snapshot = root.resolve("serverhome-anticheat").resolve("snapshot.json");
        collector.tick(List.of(observation(0, false))); collector.hit(ID);
        Thread.sleep(2100); collector.tick(List.of(observation(1, false)));
        String first = Files.readString(snapshot);
        require(first.contains("\"sequence\":1"), "first sequence");
        require(first.contains("\"movementAvailable\":true"), "movement available");
        require(first.contains("\"elytraAvailable\":false"), "not gliding unavailable");
        require(first.contains("\"combatAvailable\":true"), "combat available");
        require(!first.contains("\"hitsPerSecond\":0.0"), "melee counter");
        collector.tick(List.of(observation(2, true))); Thread.sleep(2100); collector.tick(List.of(observation(3, true)));
        String second = Files.readString(snapshot);
        require(second.contains("\"sequence\":2"), "second sequence");
        require(second.contains("\"movementAvailable\":false"), "gliding horizontal unavailable");
        require(second.contains("\"elytraAvailable\":false"), "partial glide unavailable");
        Thread.sleep(2100); collector.tick(List.of(observation(4, true)));
        String third = Files.readString(snapshot);
        require(third.contains("\"elytraAvailable\":true"), "continuous glide available");
        collector.tick(List.of()); collector.tick(List.of(observation(5, false)));
        Thread.sleep(2100); collector.tick(List.of(observation(6, false)));
        String relog = Files.readString(snapshot);
        require(relog.contains("\"sequence\":4"), "sequence persists on relog");
        require(relog.contains("\"exempt\":true"), "rejoin grace");
        collector.tick(List.of(observation(30, false)));
        collector.hit(ID); Thread.sleep(2100); collector.tick(List.of(observation(31, false)));
        String discontinuity = Files.readString(snapshot);
        require(discontinuity.contains("\"exempt\":true"), "discontinuity exempts combat and movement");
        require(discontinuity.contains("\"context\":\"movement-discontinuity\""), "discontinuity context");
        require(!discontinuity.contains("\"hitsPerSecond\":0.0"), "hit retained in exempt sample");
        collector.grace(ID); collector.hit(ID); Thread.sleep(2100); collector.tick(List.of(observation(32, false)));
        String eventGrace = Files.readString(snapshot);
        require(eventGrace.contains("\"exempt\":true"), "event grace exempts combat");
        require(eventGrace.contains("\"context\":\"event-grace\""), "event grace context");
        collector.close(); require(!Files.exists(snapshot), "snapshot removed on stop");
        Files.delete(root.resolve("serverhome-anticheat")); Files.delete(root);
        require(logs.isEmpty(), "no errors: " + logs);
        System.out.println("Collector smoke tests passed");
    }
}
