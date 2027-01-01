package org.serverhome.telemetry.forge.mixin;

import net.minecraft.world.damagesource.DamageSource;
import net.minecraft.world.entity.LivingEntity;
import net.minecraft.world.entity.player.Player;
import org.serverhome.telemetry.forge.ForgeCollector;
import org.spongepowered.asm.mixin.Mixin;
import org.spongepowered.asm.mixin.injection.At;
import org.spongepowered.asm.mixin.injection.Inject;
import org.spongepowered.asm.mixin.injection.callback.CallbackInfo;

@Mixin(value = Player.class, remap = false)
public abstract class PlayerDamageMixin {
    @Inject(method = "<init>", at = @At("RETURN"))
    private void serverhome$verifyPlayer(CallbackInfo ci) { ForgeCollector.playerHookReady(); }
    @Inject(method = "actuallyHurt", at = @At("HEAD"))
    private void serverhome$begin(DamageSource source, float amount, CallbackInfo ci) {
        ForgeCollector.beginDamage((LivingEntity) (Object) this, source);
    }
    @Inject(method = "actuallyHurt", at = @At("RETURN"))
    private void serverhome$end(DamageSource source, float amount, CallbackInfo ci) {
        ForgeCollector.endDamage((LivingEntity) (Object) this, source);
    }
}
