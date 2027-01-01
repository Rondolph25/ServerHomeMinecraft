package org.serverhome.telemetry.forge;
import java.util.UUID;
import java.util.concurrent.atomic.AtomicBoolean;

public final class DamageFramesTest {
    private static final UUID PLAYER = UUID.fromString("5d1f1b1a-1e1f-4431-9988-112233445566");
    private static void check(boolean ok, String message) { if (!ok) throw new AssertionError(message); }
    public static void main(String[] args) {
        Object victim = new Object(), source = new Object();
        var accepted = new AtomicBoolean(true);
        DamageFrames.enter(victim, source, PLAYER, 20, 2);
        DamageFrames.event(victim, source, accepted::get);
        check(PLAYER.equals(DamageFrames.exit(victim, source, 19, 1)), "actual accepted damage");
        DamageFrames.enter(victim, source, PLAYER, 20, 2);
        DamageFrames.event(victim, source, accepted::get); accepted.set(false);
        check(DamageFrames.exit(victim, source, 20, 1) == null, "cancellation after callback excludes absorption");
        accepted.set(true);
        DamageFrames.enter(victim, source, PLAYER, 20, 2); DamageFrames.event(victim, source, accepted::get);
        check(DamageFrames.exit(victim, source, 20, 2) == null, "no decrease");
        DamageFrames.enter(victim, source, null, 20, 2); DamageFrames.event(victim, source, accepted::get);
        check(DamageFrames.exit(victim, source, 10, 0) == null, "not direct player melee");
        DamageFrames.enter(victim, source, PLAYER, 20, 2);
        check(DamageFrames.exit(victim, source, 10, 0) == null, "no validated event");
        Object nested = new Object();
        DamageFrames.enter(victim, source, PLAYER, 20, 0); DamageFrames.event(victim, source, accepted::get);
        DamageFrames.enter(nested, source, PLAYER, 20, 0); DamageFrames.event(nested, source, accepted::get);
        check(PLAYER.equals(DamageFrames.exit(nested, source, 19, 0)), "nested direct damage");
        check(DamageFrames.exit(victim, source, 19, 0) == null, "nested outer must not double count");
        for (int i = 0; i < 40; i++) DamageFrames.enter(victim, source, PLAYER, 20, 0);
        DamageFrames.event(victim, source, accepted::get);
        check(DamageFrames.exit(victim, source, 0, 0) == null, "overflow fails closed");
        DamageFrames.endTick();
        DamageFrames.enter(victim, source, PLAYER, 20, 0); DamageFrames.event(victim, source, accepted::get);
        check(PLAYER.equals(DamageFrames.exit(victim, source, 19, 0)), "tick cleanup recovery");
        DamageFrames.enter(victim, source, PLAYER, 20, 0);
        DamageFrames.enter(nested, source, PLAYER, 20, 0); DamageFrames.event(nested, source, accepted::get);
        check(DamageFrames.exit(victim, source, 19, 0) == null, "exceptional nested frame fails closed");
        DamageFrames.endTick();
        System.out.println("Forge damage frame tests passed");
    }
}
