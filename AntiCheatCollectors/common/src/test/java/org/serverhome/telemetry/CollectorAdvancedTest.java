package org.serverhome.telemetry;
import java.nio.file.*;
import java.util.*;
import java.util.function.Consumer;

/** Deterministic checks of hover, reach, off-axis and click-rhythm metrics using a fake monotonic clock. */
public final class CollectorAdvancedTest {
	private static final UUID ID = UUID.fromString("5d1f1b1a-1e1f-4431-9988-112233445566");
	private static final long TICK = 50_000_000L;
	private static long now = 1_000_000_000L;
	private static Collector.Observation observation(double y, boolean airborne, boolean advanced) {
		return new Collector.Observation(ID, "TestPlayer", "world", 0, y, 0, false, false, "", true, true, true, airborne, advanced);
	}
	private static void require(boolean value, String message) { if (!value) throw new AssertionError(message); }
	private static String field(String json, String name) {
		int start = json.indexOf("\"" + name + "\":") + name.length() + 3;
		int end = start;
		while (end < json.length() && ",}".indexOf(json.charAt(end)) < 0) end++;
		return json.substring(start, end);
	}
	private static String run(boolean advanced, double[] ys, boolean airborne, Consumer<Collector> events, int[] hitTicks, Collector collector, Path snapshot) throws Exception {
		int hit = 0;
		for (int i = 0; i < ys.length; i++) {
			now += TICK;
			while (hit < hitTicks.length && hitTicks[hit] == i) { events.accept(collector); hit++; }
			collector.tick(List.of(observation(ys[i], airborne, advanced)));
		}
		now += 2_000_000_000L;
		collector.tick(List.of(observation(ys[ys.length - 1], airborne, advanced)));
		return Files.readString(snapshot);
	}
	public static void main(String[] args) throws Exception {
		Path root = Path.of(args[0]); Files.createDirectories(root);
		var logs = new ArrayList<String>();
		var collector = new Collector(root, "test", logs::add, () -> now);
		Path snapshot = root.resolve("serverhome-anticheat").resolve("snapshot.json");

		double[] flat = new double[30]; Arrays.fill(flat, 70.0);
		String hover = run(true, flat, true, c -> {}, new int[0], collector, snapshot);
		require(field(hover, "advancedAvailable").equals("true"), "advanced available");
		require(Long.parseLong(field(hover, "hoverTicks")) >= 29, "sustained hover is measured: " + field(hover, "hoverTicks"));

		double[] falling = new double[30]; for (int i = 0; i < falling.length; i++) falling[i] = 90 - 0.2 * i;
		String fall = run(true, falling, true, c -> {}, new int[0], collector, snapshot);
		require(Long.parseLong(field(fall, "hoverTicks")) <= 1, "falling is not hover");

		String ground = run(true, flat, false, c -> {}, new int[0], collector, snapshot);
		require(Long.parseLong(field(ground, "hoverTicks")) == 0, "standing on the ground is not hover");

		String legacy = run(false, flat, true, c -> {}, new int[0], collector, snapshot);
		require(field(legacy, "advancedAvailable").equals("false"), "legacy adapters mark advanced data unavailable");

		double[] still = new double[30]; Arrays.fill(still, 70.0);
		int[] ticks = { 2, 10, 18, 26 };
		double[] reach = { 2.5, 3.0, 4.6, 3.1 };
		double[] angle = { 10, 100, 20, 120 };
		int[] index = { 0 };
		String combat = run(true, still, false, c -> { int i = index[0]++; c.hit(ID, reach[i], angle[i]); }, ticks, collector, snapshot);
		require(field(combat, "hitGapCount").equals("3"), "three gaps");
		require(Double.parseDouble(field(combat, "hitGapMean")) == 8.0, "mean gap");
		require(Double.parseDouble(field(combat, "hitGapStd")) == 0.0, "regular rhythm has zero deviation");
		require(Double.parseDouble(field(combat, "maxReach")) == 4.6, "maximum reach");
		require(field(combat, "offAxisHits").equals("2"), "off-axis hits");

		collector.close(); Files.delete(root.resolve("serverhome-anticheat")); Files.delete(root);
		require(logs.isEmpty(), "no errors: " + logs);
		System.out.println("Collector advanced tests passed");
	}
}
