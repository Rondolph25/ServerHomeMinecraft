package org.serverhome.telemetry.legacy;

import java.lang.reflect.*;
import java.util.*;
import java.util.function.Consumer;

/**
 * Reads player state through reflection so the same code works on the SRG-named runtime of Forge 1.7.10 / 1.12.2
 * without compiling against Minecraft. Every binding degrades gracefully: a missing binding is reported once at
 * startup and the matching signal is marked unavailable instead of being guessed.
 */
public final class LegacyAccess {
	private final Consumer<String> log;
	private final Map<String, Object> cache = new HashMap<>();
	private static final Object MISSING = new Object();
	public boolean position, profile, capabilities, ground, riding, effects;

	public LegacyAccess(Consumer<String> log) { this.log = log; }

	public static Member find(Class<?> type, boolean method, String... names) {
		for (Class<?> c = type; c != null; c = c.getSuperclass()) {
			for (String n : names) {
				try {
					if (method) { Method m = c.getDeclaredMethod(n); m.setAccessible(true); return m; }
					Field f = c.getDeclaredField(n); f.setAccessible(true); return f;
				} catch (NoSuchMethodException | NoSuchFieldException | SecurityException ignored) { }
			}
		}
		return null;
	}
	private Member cached(Class<?> type, boolean method, String... names) {
		String key = type.getName() + (method ? "()" : ".") + names[0];
		Object value = cache.get(key);
		if (value == null) { value = find(type, method, names); if (value == null) value = MISSING; cache.put(key, value); }
		return value == MISSING ? null : (Member) value;
	}
	private static Object read(Member m, Object target) throws ReflectiveOperationException {
		return m instanceof Method ? ((Method) m).invoke(target) : ((Field) m).get(target);
	}
	public Object get(Object target, String... names) {
		if (target == null) return null;
		try {
			Member m = cached(target.getClass(), false, names);
			if (m == null) m = cached(target.getClass(), true, names);
			return m == null ? null : read(m, target);
		} catch (ReflectiveOperationException | RuntimeException e) { return null; }
	}
	public double number(Object target, double fallback, String... names) {
		Object v = get(target, names);
		return v instanceof Number ? ((Number) v).doubleValue() : fallback;
	}
	public boolean flag(Object target, String... names) {
		Object v = get(target, names);
		return v instanceof Boolean && (Boolean) v;
	}
	public boolean has(Object target, String... names) {
		return target != null && (cached(target.getClass(), false, names) != null || cached(target.getClass(), true, names) != null);
	}
	/** First no-argument method whose return type simple name matches; independent of obfuscated member names. */
	public static Method byReturnType(Class<?> type, String simpleName) {
		for (Class<?> c = type; c != null; c = c.getSuperclass()) {
			for (Method m : c.getDeclaredMethods()) {
				if (m.getParameterCount() == 0 && m.getReturnType().getSimpleName().equals(simpleName)) { m.setAccessible(true); return m; }
			}
		}
		return null;
	}
	public static Field byType(Class<?> type, String simpleName) {
		for (Class<?> c = type; c != null; c = c.getSuperclass()) {
			for (Field f : c.getDeclaredFields()) {
				if (f.getType().getSimpleName().equals(simpleName)) { f.setAccessible(true); return f; }
			}
		}
		return null;
	}
	public void selfCheck(Object player) {
		position = has(player, "posX", "field_70165_s", "field_70165_t") && has(player, "posY", "field_70163_u") && has(player, "posZ", "field_70161_v");
		ground = has(player, "onGround", "field_70122_E");
		profile = byReturnType(player.getClass(), "GameProfile") != null;
		capabilities = byType(player.getClass(), "PlayerCapabilities") != null;
		riding = cached(player.getClass(), true, "getRidingEntity", "func_184187_bx") != null || cached(player.getClass(), false, "ridingEntity", "field_70154_o") != null;
		effects = has(player, "getActivePotionEffects", "func_70651_bq");
		log.accept("Telemetry bindings: position=" + position + " ground=" + ground + " profile=" + profile
			+ " capabilities=" + capabilities + " riding=" + riding + " effects=" + effects + " firstPlayerExempt=\"" + exemptReason(player) + "\"");
	}
	public UUID uuid(Object player) {
		try {
			Method m = byReturnType(player.getClass(), "GameProfile");
			Object profile = m == null ? null : m.invoke(player);
			Object id = profile == null ? null : profile.getClass().getMethod("getId").invoke(profile);
			if (id instanceof UUID) return (UUID) id;
			Object u = get(player, "getUniqueID", "func_110124_au");
			if (u instanceof UUID) return (UUID) u;
		} catch (ReflectiveOperationException | RuntimeException ignored) { }
		return null;
	}
	public String name(Object player) {
		try {
			Method m = byReturnType(player.getClass(), "GameProfile");
			Object profile = m == null ? null : m.invoke(player);
			Object n = profile == null ? null : profile.getClass().getMethod("getName").invoke(profile);
			if (n instanceof String) return (String) n;
		} catch (ReflectiveOperationException | RuntimeException ignored) { }
		Object n = get(player, "getName", "func_70005_c_", "getCommandSenderName");
		return n instanceof String ? (String) n : "unknown";
	}
	public boolean flying(Object player) {
		try {
			Field f = byType(player.getClass(), "PlayerCapabilities");
			Object caps = f == null ? null : f.get(player);
			return caps != null && (flag(caps, "isFlying", "field_75100_b") || flag(caps, "allowFlying", "field_75101_c"));
		} catch (ReflectiveOperationException | RuntimeException e) { return false; }
	}
	public boolean creative(Object player) {
		try {
			Field f = byType(player.getClass(), "PlayerCapabilities");
			Object caps = f == null ? null : f.get(player);
			return caps != null && flag(caps, "isCreativeMode", "field_75098_d");
		} catch (ReflectiveOperationException | RuntimeException e) { return false; }
	}
	public boolean riding(Object player) {
		// 1.12.2 exposes getRidingEntity(); field_70154_o is only the riding entity on 1.7.10, so it is used only when no such method exists.
		Member method = cached(player.getClass(), true, "getRidingEntity", "func_184187_bx");
		try {
			if (method != null) return read(method, player) != null;
			Member field = cached(player.getClass(), false, "ridingEntity", "field_70154_o");
			return field != null && read(field, player) != null;
		} catch (ReflectiveOperationException | RuntimeException e) { return false; }
	}
	/** Speed, jump, levitation, slow falling and dolphin's grace are identified from the effect's own description. */
	public boolean movementEffect(Object player) {
		Object effects = get(player, "getActivePotionEffects", "func_70651_bq");
		if (!(effects instanceof Collection)) return false;
		for (Object effect : (Collection<?>) effects) {
			String text = String.valueOf(effect).toLowerCase(Locale.ROOT);
			if (text.contains("movespeed") || text.contains("jump") || text.contains("levitation") || text.contains("slowfall") || text.contains("dolphin")) return true;
		}
		return false;
	}
	public String exemptReason(Object player) {
		if (creative(player)) return "creative";
		if (flying(player)) return "flying-allowed";
		if (riding(player)) return "riding";
		if (movementEffect(player)) return "movement-effect";
		if (flag(player, "isInWater", "func_70090_H")) return "water";
		if (flag(player, "isInLava", "func_180799_ab", "func_70058_J")) return "lava";
		if (flag(player, "isOnLadder", "func_70617_f_")) return "climbing";
		return "";
	}
	public static boolean onGround(LegacyAccess a, Object player) { return a.flag(player, "onGround", "field_70122_E"); }
}
