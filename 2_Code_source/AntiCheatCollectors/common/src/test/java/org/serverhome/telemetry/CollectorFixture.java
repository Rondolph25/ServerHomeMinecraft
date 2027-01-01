package org.serverhome.telemetry;
import java.nio.file.*;
import java.util.*;
import java.util.regex.*;

/** Synthetic per-tick inputs for common-sampler and consumer interoperability checks. */
public final class CollectorFixture {
    private static final UUID WALKER = UUID.fromString("5d1f1b1a-1e1f-4431-9988-112233445566");
    private static final UUID GLIDER = UUID.fromString("5d1f1b1a-1e1f-4431-9988-112233445567");
    private static void require(boolean value, String reason) { if (!value) throw new AssertionError(reason); }
    private static double number(String json, String key) {
        Matcher m = Pattern.compile("\\\"" + key + "\\\":([0-9.Ee+-]+)").matcher(json);
        require(m.find(), "missing " + key); return Double.parseDouble(m.group(1));
    }
    private static Collector.Observation sample(UUID id, String name, double x, double y, boolean gliding, boolean combat) {
        return new Collector.Observation(id, name, "world", x, y, 0, gliding, false, "", true, combat, true);
    }
    public static void main(String[] args) throws Exception {
        Path base = Path.of(args[0]);
        Map<String, Collector> collectors = new LinkedHashMap<>();
        List<String> errors = new ArrayList<>();
        for (String loader : List.of("paper", "fabric", "forge", "neoforge"))
            collectors.put(loader, new Collector(base.resolve(loader), loader, errors::add));
        long start = System.nanoTime(); int tick = 0;
        while (System.nanoTime() - start < 13_000_000_000L) {
            for (var entry : collectors.entrySet()) {
                boolean combat = !entry.getKey().equals("forge");
                // Repeated back-and-forth motion has near-zero net displacement but nonzero path length.
                double x = tick % 2 == 0 ? 0.0 : 0.2;
                entry.getValue().tick(List.of(sample(WALKER, "WalkingTest", x, 64, false, combat), sample(GLIDER, "GlidingTest", x, 80 + x, true, combat)));
                if (tick % 20 == 5 && combat) entry.getValue().hit(WALKER);
            }
            tick++; Thread.sleep(50);
        }
        require(errors.isEmpty(), "collector errors: " + errors);
        for (String loader : collectors.keySet()) {
            Path file = base.resolve(loader).resolve("serverhome-anticheat").resolve("snapshot.json");
            String json = Files.readString(file);
            require(json.contains("\"source\":\"" + loader + "\""), loader + " source");
            String[] players = json.substring(json.indexOf("[{") + 1, json.lastIndexOf(']')).split("\\},\\{");
            require(players.length == 2, loader + " player count");
            String walker = players[0], glider = players[1];
            require(number(walker, "horizontalSpeed") > 1, loader + " walking speed");
            require(number(walker, "ticks") >= 30, loader + " tick count");
            require(walker.contains("\"movementAvailable\":true"), loader + " walk availability");
            require(walker.contains("\"elytraAvailable\":false"), loader + " walk elytra unavailable");
            require(walker.contains("\"exempt\":false"), loader + " warmup grace expired");
            require(number(glider, "elytraSpeed") > 1, loader + " gliding speed");
            require(glider.contains("\"movementAvailable\":false"), loader + " glide walk unavailable");
            require(glider.contains("\"elytraAvailable\":true"), loader + " glide availability");
            if (loader.equals("forge")) require(walker.contains("\"combatAvailable\":false"), "Forge capability disclosure");
            else { require(walker.contains("\"combatAvailable\":true"), loader + " combat availability"); require(number(walker, "hitsPerSecond") > 0, loader + " hit count"); }
            System.out.printf("%s horizontal=%.3f elytra=%.3f ticks=%.0f combat=%s fixture=%s%n", loader, number(walker, "horizontalSpeed"), number(glider, "elytraSpeed"), number(walker, "ticks"), !loader.equals("forge"), file);
        }
        // Leave snapshots as explicit synthetic fixtures; the consumer must refresh timestamps.
    }
}
