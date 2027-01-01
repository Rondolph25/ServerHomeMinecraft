package org.serverhome.telemetry;

import org.serverhome.telemetry.forge.ForgeCombatEvidence;
import org.serverhome.telemetry.forge.ForgeMovementContext;

import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.UUID;
import java.util.function.LongSupplier;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public final class Forge1201SignalTest {
	private static final UUID PLAYER = UUID.fromString("5d1f1b1a-1e1f-4431-9988-112233445566");
	private static final long SECOND = 1_000_000_000L;

	private static final class TestClock implements LongSupplier {
		long now;
		@Override public long getAsLong() { return now; }
		void atSeconds(double seconds) { now = (long) (seconds * SECOND); }
	}

	private static void require(boolean condition, String message) {
		if (!condition) throw new AssertionError(message);
	}

	private static double number(String json, String key) {
		Matcher matcher = Pattern.compile("\\\"" + key + "\\\":([0-9.Ee+-]+)").matcher(json);
		require(matcher.find(), "missing " + key + " in " + json);
		return Double.parseDouble(matcher.group(1));
	}

	private static String snapshot(Path root) throws Exception {
		return Files.readString(root.resolve("serverhome-anticheat").resolve("snapshot.json"));
	}

	private static void readerContractIsUnchanged(String json) {
		require(json.startsWith("{\"schema\":1,\"source\":\"forge\""), "schema-1 reader marker");
		Set<String> actual = new HashSet<>();
		Matcher keys = Pattern.compile("\\\"([A-Za-z][A-Za-z0-9]*)\\\":").matcher(json);
		while (keys.find()) actual.add(keys.group(1));
		Set<String> expected = Set.of("schema", "source", "generatedUtc", "session", "players", "uuid", "name", "capturedUtc", "sequence", "seconds", "ticks", "horizontalSpeed", "elytraSpeed", "hitsPerSecond", "exempt", "context", "movementAvailable", "combatAvailable", "elytraAvailable", "advancedAvailable", "hoverTicks", "maxReach", "offAxisHits", "hitGapCount", "hitGapMean", "hitGapStd");
		require(actual.equals(expected), "snapshot field contract changed: " + actual);
	}

	private static Collector collector(Path root, TestClock clock, List<String> errors) {
		return new Collector(root, "forge", errors::add, clock);
	}

	private static Collector.Observation sample(double x, String world, boolean exempt, String context) {
		return new Collector.Observation(PLAYER, "TestPlayer", world, x, 64, 0, false, exempt, context, true, true, true);
	}

	private static void wallClockRateSurvivesLag(Path root) throws Exception {
		TestClock clock = new TestClock();
		List<String> errors = new ArrayList<>();
		Collector collector = collector(root, clock, errors);
		collector.tick(List.of(sample(0, "overworld", false, "")));
		for (int tick = 1; tick <= 50; tick++) {
			clock.atSeconds(tick * 0.2);
			collector.tick(List.of(sample(tick * 1.12, "overworld", false, "")));
		}
		collector.tick(List.of(sample(56, "overworld", false, "")));
		for (int tick = 1; tick <= 10; tick++) {
			clock.atSeconds(10 + tick * 0.2);
			collector.tick(List.of(sample(56 + tick * 1.12, "overworld", false, "")));
		}
		String json = snapshot(root);
		require(Math.abs(number(json, "horizontalSpeed") - 5.6) < 0.01, "lagged wall-clock rate");
		require(number(json, "ticks") == 11, "lag interval tick count");
		require(!json.contains("\"exempt\":true"), "ordinary lag after join grace is not an exemption");
		collector.close();
		require(errors.isEmpty(), "lag sample errors: " + errors);
	}

	private static void highRateIsOnlyEvidence(Path root) throws Exception {
		TestClock clock = new TestClock();
		List<String> errors = new ArrayList<>();
		Collector collector = collector(root, clock, errors);
		collector.tick(List.of(sample(0, "overworld", false, "")));
		for (int tick = 1; tick <= 200; tick++) {
			clock.atSeconds(tick * 0.05);
			collector.tick(List.of(sample(0, "overworld", false, "")));
		}
		collector.tick(List.of(sample(0, "overworld", false, "")));
		require(ForgeCombatEvidence.recordAcceptedHit(collector, PLAYER, true, true, false, 2.0), "positive direct melee accepted");
		require(!ForgeCombatEvidence.recordAcceptedHit(collector, PLAYER, false, true, false, 2.0), "non-melee damage is not counted");
		require(!ForgeCombatEvidence.recordAcceptedHit(collector, PLAYER, true, false, false, 2.0), "indirect damage is not counted");
		require(!ForgeCombatEvidence.recordAcceptedHit(collector, PLAYER, true, true, true, 2.0), "canceled damage is not counted");
		for (int tick = 1; tick <= 40; tick++) {
			clock.atSeconds(10 + tick * 0.05);
			collector.tick(List.of(sample(tick * 0.6, "overworld", false, "")));
		}
		String json = snapshot(root);
		readerContractIsUnchanged(json);
		require(Math.abs(number(json, "horizontalSpeed") - 12.0) < 0.01, "high-rate movement remains visible");
		require(Math.abs(number(json, "hitsPerSecond") - 0.5) < 0.01, "accepted hits are rates, not clicks");
		require(json.contains("\"movementAvailable\":true"), "movement evidence available");
		require(json.contains("\"combatAvailable\":true"), "combat evidence available");
		require(!json.contains("\"exempt\":true"), "candidate signal after join grace remains reviewable");
		require(!json.contains("banned") && !json.contains("kick"), "telemetry does not punish");
		require(errors.isEmpty(), "candidate signal errors: " + errors);
		collector.close();
	}

	private static void legalContextsAndDamageGrace(Path root) throws Exception {
		TestClock clock = new TestClock();
		List<String> errors = new ArrayList<>();
		Collector collector = collector(root, clock, errors);
		collector.tick(List.of(sample(0, "overworld", false, "")));
		clock.atSeconds(0.25);
		collector.grace(PLAYER);
		collector.tick(List.of(sample(1.5, "overworld", true, "event-grace")));
		for (int tick = 2; tick <= 8; tick++) {
			clock.atSeconds(tick * 0.25);
			collector.tick(List.of(sample(tick * 1.5, "overworld", true, "water")));
		}
		clock.atSeconds(2.0);
		collector.tick(List.of(sample(12, "overworld", true, "water")));
		String json = snapshot(root);
		require(json.contains("\"exempt\":true"), "damage and legal movement context exempt interval");
		require(json.contains("\"context\":\"water\""), "latest legal context is disclosed");
		require(number(json, "horizontalSpeed") > 1, "exempt movement remains observable for review");
		require(errors.isEmpty(), "context sample errors: " + errors);
		collector.close();
	}

	private static void discontinuitiesAreConservative(Path root) throws Exception {
		TestClock clock = new TestClock();
		List<String> errors = new ArrayList<>();
		Collector collector = collector(root, clock, errors);
		collector.tick(List.of(sample(0, "overworld", false, "")));
		clock.atSeconds(0.05);
		collector.tick(List.of(sample(5, "overworld", false, "")));
		clock.atSeconds(2.0);
		collector.tick(List.of(sample(5.1, "overworld", false, "")));
		String json = snapshot(root);
		require(json.contains("\"exempt\":true"), "large displacement is exempted");
		require(json.contains("\"context\":\"movement-discontinuity\""), "discontinuity reason is disclosed");
		collector.close();

		Path worldRoot = root.resolveSibling(root.getFileName() + "-world-change");
		TestClock worldClock = new TestClock();
		Collector worldCollector = collector(worldRoot, worldClock, errors);
		worldCollector.tick(List.of(sample(0, "overworld", false, "")));
		worldClock.atSeconds(2.0);
		worldCollector.tick(List.of(sample(0, "the_nether", false, "")));
		String worldJson = snapshot(worldRoot);
		require(worldJson.contains("\"context\":\"world-change\""), "world change reason is disclosed");
		worldCollector.close();
		require(errors.isEmpty(), "discontinuity errors: " + errors);
	}

	private static void knownLegalMovementContextsAreClassified() {
		require(ForgeMovementContext.classify(false, false, false, false, false, false, false, false).isEmpty(), "ordinary walking has no exemption");
		require(ForgeMovementContext.classify(true, false, false, false, false, false, false, false).equals("vehicle"), "vehicle context");
		require(ForgeMovementContext.classify(false, true, false, false, false, false, false, false).equals("flight"), "flight context");
		require(ForgeMovementContext.classify(false, false, true, false, false, false, false, false).equals("gamemode"), "game mode context");
		require(ForgeMovementContext.classify(false, false, false, true, false, false, false, false).equals("water"), "water context");
		require(ForgeMovementContext.classify(false, false, false, false, true, false, false, false).equals("lava"), "lava context");
		require(ForgeMovementContext.classify(false, false, false, false, false, true, false, false).equals("climbable"), "climbable context");
		require(ForgeMovementContext.classify(false, false, false, false, false, false, true, false).equals("special-block"), "special block context");
		require(ForgeMovementContext.classify(false, false, false, false, false, false, false, true).equals("effect"), "movement effect context");
	}

	private static void combatEvidenceRequiresAcceptedDirectMelee() {
		require(ForgeCombatEvidence.acceptedDirectMelee(true, true, false, 0.1), "positive melee hit accepted");
		require(!ForgeCombatEvidence.acceptedDirectMelee(false, true, false, 4), "non-player damage excluded");
		require(!ForgeCombatEvidence.acceptedDirectMelee(true, false, false, 4), "indirect/projectile attack excluded");
		require(!ForgeCombatEvidence.acceptedDirectMelee(true, true, true, 4), "canceled damage excluded");
		require(!ForgeCombatEvidence.acceptedDirectMelee(true, true, false, 0), "zero damage excluded");
		require(!ForgeCombatEvidence.acceptedDirectMelee(true, true, false, -1), "negative damage excluded");
		require(!ForgeCombatEvidence.acceptedDirectMelee(true, true, false, Double.NaN), "NaN damage excluded");
		require(!ForgeCombatEvidence.acceptedDirectMelee(true, true, false, Double.POSITIVE_INFINITY), "infinite damage excluded");
	}

	private static void prolongedStallRejectsStaleData(Path root) throws Exception {
		TestClock clock = new TestClock();
		List<String> errors = new ArrayList<>();
		Collector collector = collector(root, clock, errors);
		collector.tick(List.of(sample(0, "overworld", false, "")));
		clock.atSeconds(2);
		collector.tick(List.of(sample(1, "overworld", false, "")));
		require(Files.exists(root.resolve("serverhome-anticheat").resolve("snapshot.json")), "initial snapshot written");
		clock.atSeconds(20);
		collector.tick(List.of(sample(2, "overworld", false, "")));
		require(!Files.exists(root.resolve("serverhome-anticheat").resolve("snapshot.json")), "stale snapshot removed after long stall");
		require(errors.size() == 1 && errors.get(0).contains("15 seconds"), "long stall reported once");
		collector.close();
	}

	public static void main(String[] args) throws Exception {
		Path output = Path.of(args[0]);
		Files.createDirectories(output);
		wallClockRateSurvivesLag(output.resolve("lag"));
		highRateIsOnlyEvidence(output.resolve("high-rate"));
		legalContextsAndDamageGrace(output.resolve("contexts"));
		discontinuitiesAreConservative(output.resolve("discontinuity"));
		knownLegalMovementContextsAreClassified();
		combatEvidenceRequiresAcceptedDirectMelee();
		prolongedStallRejectsStaleData(output.resolve("long-stall"));
		System.out.println("Forge 1.20.1 synthetic signal tests passed: seven scenario groups; 5.6 blocks/s at 5 TPS, 12.0 candidate blocks/s; no punitive output");
	}
}
