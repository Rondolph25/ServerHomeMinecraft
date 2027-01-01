package org.serverhome.telemetry.legacy;

import org.serverhome.telemetry.Collector;

import java.lang.reflect.*;
import java.nio.file.Paths;
import java.util.*;
import java.util.logging.Logger;

/** Version independent glue between the Forge events of 1.7.10 / 1.12.2 and the Java 8 Collector. */
public final class LegacyCore {
	private final Collector collector;
	private final LegacyAccess access;
	private final Logger logger = Logger.getLogger("ServerHomeTelemetry");
	private final String[] managerTypes = { "PlayerList", "ServerConfigurationManager" };
	private boolean checked;
	private Method managerMethod, listMethod;
	private Field listField;

	public LegacyCore(String source) {
		collector = new Collector(Paths.get(".").toAbsolutePath().normalize(), source, message -> log("warn", message));
		access = new LegacyAccess(message -> log("info", message));
	}

	/** Minecraft logs through log4j, which does not receive java.util.logging records on these versions; java.util.logging is the fallback. */
	private void log(String level, String message) {
		try {
			Object log4j = Class.forName("org.apache.logging.log4j.LogManager").getMethod("getLogger", String.class).invoke(null, "ServerHomeTelemetry");
            Class.forName("org.apache.logging.log4j.Logger").getMethod(level, String.class).invoke(log4j, message);
		} catch (ReflectiveOperationException | RuntimeException | LinkageError e) {
			if (level.equals("warn")) logger.warning(message); else logger.info(message);
		}
	}

	public void close() { collector.close(); }

	/** Reads a public/private field or getter of an event object. */
	public Object read(Object event, String... names) { return access.get(event, names); }

	public void grace(Object player) {
		UUID id = player == null ? null : access.uuid(player);
		if (id != null) collector.grace(id);
	}

	public void hit(Object attacker) {
		UUID id = attacker == null ? null : access.uuid(attacker);
		if (id != null) collector.hit(id);
	}

	/** The victim of a damage event is only counted when it is a player (its class exposes a GameProfile). */
	public void hurt(Object victim) {
		if (victim != null && LegacyAccess.byReturnType(victim.getClass(), "GameProfile") != null) grace(victim);
	}

	public void tick(Object server) {
		if (server == null) return;
		List<?> players = players(server);
		if (players == null) return;
		List<Collector.Observation> observations = new ArrayList<>(players.size());
		for (Object p : players) {
			if (!checked) { access.selfCheck(p); checked = true; }
			UUID id = access.uuid(p);
			if (id == null) continue;
			boolean movement = access.position && access.ground;
			String reason = access.exemptReason(p);
			boolean gliding = access.flag(p, "isElytraFlying", "func_184613_cA");
			double dimension = access.number(p, 0, "dimension", "field_71093_bK");
			observations.add(new Collector.Observation(id, access.name(p), "dim" + (int) dimension,
				access.number(p, 0, "posX", "field_70165_s", "field_70165_t"),
				access.number(p, 0, "posY", "field_70163_u"),
				access.number(p, 0, "posZ", "field_70161_v"),
				gliding, !reason.isEmpty(), reason, movement, true, access.has(p, "isElytraFlying", "func_184613_cA"),
				!LegacyAccess.onGround(access, p), false));
		}
		collector.tick(observations);
	}

	private boolean warned;

	private void bindingFailed(String message) {
		if (!warned) { warned = true; log("warn", "Telemetry: " + message); }
	}

	private List<?> players(Object server) {
		try {
			if (managerMethod == null) {
				Method m = null;
				for (String type : managerTypes) { m = LegacyAccess.byReturnType(server.getClass(), type); if (m != null) break; }
				if (m == null) { bindingFailed("player manager binding not found"); return null; }
				managerMethod = m;
			}
			Object manager = managerMethod.invoke(server);
			if (manager == null) return null;
			if (listField == null && listMethod == null) {
				// 1.7.10 declares a raw List (field_72404_b), so the element type is only checked when it is available.
				for (Class<?> c = manager.getClass(); c != null && listField == null; c = c.getSuperclass()) {
					for (Field f : c.getDeclaredFields()) {
						if (!List.class.isAssignableFrom(f.getType())) continue;
						boolean named = f.getName().equals("playerEntityList") || f.getName().equals("field_72404_b");
						if (named || f.getGenericType().toString().contains("EntityPlayerMP")) { f.setAccessible(true); listField = f; break; }
					}
				}
				if (listField == null) {
					for (Method candidate : manager.getClass().getMethods()) {
						if (candidate.getParameterCount() == 0 && List.class.isAssignableFrom(candidate.getReturnType()) && candidate.getGenericReturnType().toString().contains("EntityPlayerMP")) { listMethod = candidate; break; }
					}
				}
				if (listField == null && listMethod == null) { bindingFailed("player list binding not found"); return null; }
			}
			Object list = listField != null ? listField.get(manager) : listMethod.invoke(manager);
			return list instanceof List ? new ArrayList<Object>((List<?>) list) : null;
		} catch (ReflectiveOperationException | RuntimeException e) { bindingFailed("player list unreadable: " + e); return null; }
	}
}