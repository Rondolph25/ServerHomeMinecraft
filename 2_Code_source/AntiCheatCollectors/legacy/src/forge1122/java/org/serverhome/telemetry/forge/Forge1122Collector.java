package org.serverhome.telemetry.forge;

import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.event.entity.living.LivingHurtEvent;
import net.minecraftforge.event.entity.player.AttackEntityEvent;
import net.minecraftforge.fml.common.FMLCommonHandler;
import net.minecraftforge.fml.common.Mod;
import net.minecraftforge.fml.common.event.FMLInitializationEvent;
import net.minecraftforge.fml.common.event.FMLServerStoppedEvent;
import net.minecraftforge.fml.common.eventhandler.EventPriority;
import net.minecraftforge.fml.common.eventhandler.SubscribeEvent;
import net.minecraftforge.fml.common.gameevent.PlayerEvent;
import net.minecraftforge.fml.common.gameevent.TickEvent;
import org.serverhome.telemetry.legacy.LegacyCore;

import java.lang.reflect.Method;

@Mod(modid = "serverhome_anticheat", name = "ServerHome Anti-Cheat Telemetry", version = "1.0.0", acceptableRemoteVersions = "*", serverSideOnly = true)
public final class Forge1122Collector {
	private LegacyCore core;
	private Method serverAccessor;
	private Object handler;

	@Mod.EventHandler
	public void init(FMLInitializationEvent event) {
		core = new LegacyCore("forge-1.12.2");
		MinecraftForge.EVENT_BUS.register(this);
	}

	@Mod.EventHandler
	public void stopped(FMLServerStoppedEvent event) {
		if (core != null) core.close();
	}

	@SubscribeEvent
	public void tick(TickEvent.ServerTickEvent event) {
		if (event.phase != TickEvent.Phase.END || core == null) return;
		try {
			if (handler == null) { handler = FMLCommonHandler.instance(); serverAccessor = handler.getClass().getMethod("getMinecraftServerInstance"); }
			core.tick(serverAccessor.invoke(handler));
		} catch (ReflectiveOperationException | RuntimeException e) { /* next tick retries */ }
	}

	@SubscribeEvent
	public void respawn(PlayerEvent.PlayerRespawnEvent event) { if (core != null) core.grace(core.read(event, "player")); }

	@SubscribeEvent
	public void dimension(PlayerEvent.PlayerChangedDimensionEvent event) { if (core != null) core.grace(core.read(event, "player")); }

	@SubscribeEvent(priority = EventPriority.LOWEST, receiveCanceled = false)
	public void attack(AttackEntityEvent event) {
		if (core != null && !event.isCanceled()) core.hit(core.read(event, "getEntityPlayer", "entityPlayer"));
	}

	@SubscribeEvent(priority = EventPriority.LOWEST, receiveCanceled = false)
	public void hurt(LivingHurtEvent event) {
		if (core != null && !event.isCanceled()) core.hurt(core.read(event, "getEntityLiving", "entityLiving"));
	}
}
