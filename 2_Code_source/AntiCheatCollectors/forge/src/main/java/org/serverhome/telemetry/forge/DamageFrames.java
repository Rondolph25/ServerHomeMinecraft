package org.serverhome.telemetry.forge;

import java.util.ArrayDeque;
import java.util.UUID;
import java.util.function.BooleanSupplier;

/** Server-thread method frames; nested damage is deliberately excluded. */
public final class DamageFrames {
    private static final int LIMIT = 32;
    private static final ThreadLocal<Stack> STACK = ThreadLocal.withInitial(Stack::new);
    private static final class Stack { final ArrayDeque<Frame> frames = new ArrayDeque<>(); boolean poisoned; }
    private static final class Frame {
        final Object target, source; final UUID attacker; final double before;
        BooleanSupplier accepted; boolean invalid;
        Frame(Object target, Object source, UUID attacker, double before) {
            this.target = target; this.source = source; this.attacker = attacker; this.before = before;
        }
    }
    public static void enter(Object target, Object source, UUID attacker, double health, double absorption) {
        Stack s = STACK.get();
        if (s.poisoned) return;
        if (!s.frames.isEmpty()) for (Frame f : s.frames) f.invalid = true;
        if (s.frames.size() >= LIMIT) { s.frames.clear(); s.poisoned = true; return; }
        s.frames.push(new Frame(target, source, attacker, health + absorption));
    }
    public static void event(Object target, Object source, BooleanSupplier accepted) {
        Stack s = STACK.get(); if (s.poisoned || s.frames.isEmpty()) return;
        Frame f = s.frames.peek();
        if (f.target == target && f.source == source) f.accepted = accepted;
    }
    public static UUID exit(Object target, Object source, double health, double absorption) {
        Stack s = STACK.get();
        if (s.poisoned || s.frames.isEmpty()) return null;
        Frame f = s.frames.pop();
        if (f.target != target || f.source != source) { s.frames.clear(); s.poisoned = true; return null; }
        double after = health + absorption;
        if (f.invalid || f.attacker == null || f.accepted == null || !f.accepted.getAsBoolean()
                || !Double.isFinite(f.before) || !Double.isFinite(after) || !(after < f.before)) return null;
        return f.attacker;
    }
    public static void endTick() { STACK.remove(); }
    private DamageFrames() {}
}
