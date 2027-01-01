package org.serverhome.telemetry.forge;

import cpw.mods.fml.common.FMLCommonHandler;
import cpw.mods.fml.common.Mod;
import cpw.mods.fml.common.event.FMLInitializationEvent;
import cpw.mods.fml.common.event.FMLServerStoppedEvent;
import cpw.mods.fml.common.eventhandler.EventPriority;
import cpw.mods.fml.common.eventhandler.SubscribeEvent;
import cpw.mods.fml.common.gameevent.PlayerEvent;
import cpw.mods.fml.common.gameevent.TickEvent;
import net.minecraftforge.common.MinecraftForge;
import net.minecraftforge.event.entity.living.LivingHurtEvent;
import net.minecraftforge.event.entity.player.AttackEntityEvent;
import org.serverhome.telemetry.legacy.LegacyCore;

import java.lang.reflect.Method;

@Mod(modid = "serverhome_anticheat", name = "ServerHome Anti-Cheat Telemetry", version = "1.0.0", acceptableRemoteVersions = "*")
public final class Forge1710Collector {
	private LegacyCore core;
	private Method serverAccessor;
	private Object handler;

	@Mod.EventHandler
	public void init(FMLInitializationEvent event) {
		core = new LegacyCore("forge-1.7.10");
		FMLCommonHandler.instance().bus().register(this);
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

	@SubscribeEvent(priority = EventPriority.LOWEST)
	public void attack(AttackEntityEvent event) {
		if (core != null && !event.isCanceled()) core.hit(core.read(event, "entityPlayer", "getEntityPlayer"));
	}

	@SubscribeEvent(priority = EventPriority.LOWEST)
	public void hurt(LivingHurtEvent event) {
		if (core != null && !event.isCanceled()) core.hurt(core.read(event, "entityLiving", "getEntityLiving"));
	}
}
