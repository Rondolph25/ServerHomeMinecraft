package org.serverhome.telemetry.fabric;

import net.fabricmc.api.DedicatedServerModInitializer;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerTickEvents;
import net.fabricmc.fabric.api.event.lifecycle.v1.ServerLifecycleEvents;
import net.fabricmc.fabric.api.entity.event.v1.ServerPlayerEvents;
import net.fabricmc.fabric.api.entity.event.v1.ServerEntityWorldChangeEvents;
import net.minecraft.server.level.ServerPlayer;
import net.minecraft.world.effect.MobEffects;
import org.serverhome.telemetry.Collector;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.logging.Logger;

public final class FabricCollector implements DedicatedServerModInitializer {
    private Collector collector;
    @Override public void onInitializeServer() {
        collector = new Collector(Path.of(".").toAbsolutePath().normalize(), "fabric", Logger.getLogger("ServerHomeTelemetry")::warning);
        ServerLifecycleEvents.SERVER_STOPPED.register(server -> collector.close());
        ServerTickEvents.END_SERVER_TICK.register(server -> {
            var players = new ArrayList<Collector.Observation>();
            for (ServerPlayer p : server.getPlayerList().getPlayers()) {
                String reason = "";
                if (p.isPassenger()) reason = "vehicle";
                else if (p.getAbilities().mayfly || p.getAbilities().flying) reason = "flight";
                else if (p.isCreative() || p.isSpectator()) reason = "gamemode";
                else if (p.isInWater()) reason = "water";
                else if (p.hasEffect(MobEffects.MOVEMENT_SPEED) || p.hasEffect(MobEffects.LEVITATION)) reason = "effect";
                players.add(new Collector.Observation(p.getUUID(), p.getGameProfile().getName(), p.level().dimension().location().toString(), p.getX(), p.getY(), p.getZ(), p.isFallFlying(), !reason.isEmpty(), reason, true, DamageEvents.combatAvailable(), true));
            }
            collector.tick(players);
        });
        ServerPlayerEvents.AFTER_RESPAWN.register((oldPlayer, player, alive) -> collector.grace(player.getUUID()));
        ServerEntityWorldChangeEvents.AFTER_PLAYER_CHANGE_WORLD.register((player, origin, destination) -> collector.grace(player.getUUID()));
        DamageEvents.register(collector);
    }
}
