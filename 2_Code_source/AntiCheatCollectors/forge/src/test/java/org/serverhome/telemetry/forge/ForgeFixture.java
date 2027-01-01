package org.serverhome.telemetry.forge;

import org.serverhome.telemetry.Collector;
import java.nio.file.*;
import java.util.*;
import java.util.regex.*;

/** Synthetic DamageFrames-to-sampler fixture; no Minecraft Mixin is loaded. */
public final class ForgeFixture {
    private static double number(String text, String key) {
        var match = Pattern.compile("\\\"" + key + "\\\":([0-9.Ee+-]+)").matcher(text);
        if (!match.find()) throw new AssertionError("Missing " + key);
        return Double.parseDouble(match.group(1));
    }
    public static void main(String[] args) throws Exception {
        Path root = Path.of(args[0]);
        var id = UUID.fromString("5d1f1b1a-1e1f-4431-9988-112233445566");
        var errors = new ArrayList<String>();
        var collector = new Collector(root, "forge", errors::add);
        Object victim = new Object(), source = new Object();
        long start = System.nanoTime(); int tick = 0;
        while (System.nanoTime() - start < 13_000_000_000L) {
            double x = tick % 2 == 0 ? 0 : 0.2;
            collector.tick(List.of(new Collector.Observation(id, "WalkingTest", "world", x, 64, 0, false, false, "", true, false, true)));
            if (tick % 20 == 5) {
                DamageFrames.enter(victim, source, id, 20, 0);
                DamageFrames.event(victim, source, () -> true);
                UUID hit = DamageFrames.exit(victim, source, 19, 0);
                if (!id.equals(hit)) throw new AssertionError("Accepted damage was not returned");
                collector.hit(hit);
                DamageFrames.enter(victim, source, id, 20, 0);
                DamageFrames.event(victim, source, () -> false);
                if (DamageFrames.exit(victim, source, 19, 0) != null) throw new AssertionError("Cancelled damage was counted");
            }
            DamageFrames.endTick(); tick++; Thread.sleep(50);
        }
        Path file = root.resolve("serverhome-anticheat").resolve("snapshot.json");
        String json = Files.readString(file);
        if (!errors.isEmpty() || !json.contains("\"combatAvailable\":false") || number(json, "hitsPerSecond") <= 0 || number(json, "horizontalSpeed") <= 0)
            throw new AssertionError("Fixture validation failed: " + errors);
        System.out.printf("Synthetic Forge frames-to-sampler: combatAvailable=false; hitsPerSecond=%.3f; fixture=%s%n", number(json, "hitsPerSecond"), file);
    }
}
