import java.nio.file.*;
import java.util.*;
import java.util.jar.*;
import java.util.regex.*;
import org.objectweb.asm.*;
import org.objectweb.asm.tree.*;

public class VerifyProductionBindings {
    static Map<String,ClassNode> cache = new HashMap<>();
    static List<JarFile> jars = new ArrayList<>();
    static ClassNode read(String name) throws Exception {
        if(cache.containsKey(name)) return cache.get(name);
        for (var jar : jars) {
            var entry=jar.getJarEntry(name+".class");
            if(entry != null) { var node=new ClassNode(); try (var in=jar.getInputStream(entry)) {new ClassReader(in).accept(node, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES);} cache.put(name,node); return node; }
        }
        try (var in = ClassLoader.getSystemResourceAsStream(name + ".class")) {
            if (in != null) { var node = new ClassNode(); new ClassReader(in).accept(node, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES); cache.put(name, node); return node; }
        }
        return null;
    }
    static boolean method(String owner, String name, String desc, Set<String> seen) throws Exception {
        if(!seen.add(owner)) return false;
        ClassNode node=read(owner); if(node==null) return false;
        if(node.methods.stream().anyMatch(m -> m.name.equals(name) && m.desc.equals(desc))) return true;
        if(name.equals("<init>")) return false;
        if(node.superName != null && method(node.superName,name,desc,seen)) return true;
        for(String i: node.interfaces) if(method(i,name,desc,seen)) return true;
        return false;
    }
    static boolean field(String owner, String name, String desc, Set<String> seen) throws Exception {
        if(!seen.add(owner)) return false;
        ClassNode node=read(owner); if(node==null) return false;
        if(node.fields.stream().anyMatch(f -> f.name.equals(name) && f.desc.equals(desc))) return true;
        if(node.superName != null && field(node.superName,name,desc,seen)) return true;
        for(String i: node.interfaces) if(field(i,name,desc,seen)) return true;
        return false;
    }
    public static void main(String[] args) throws Exception {
        jars.add(new JarFile(args[0]));
        jars.add(new JarFile(args[2]));
        try (var walk=Files.walk(Path.of(args[1]))) { walk.filter(p->p.toString().endsWith(".jar") && !p.toString().equals(args[0])).forEach(p->{try{jars.add(new JarFile(p.toFile()));}catch(Exception e){throw new RuntimeException(e);}}); }
        int checked=0; Set<String> unique=new TreeSet<>();
        try(var mod=new JarFile(args[2])) {
            for(var entries=mod.entries();entries.hasMoreElements();) { var e=entries.nextElement();
                if(!e.getName().endsWith(".class") || !e.getName().startsWith("org/serverhome/telemetry/forge/")) continue;
                var node=new ClassNode(); try(var in=mod.getInputStream(e)){new ClassReader(in).accept(node,ClassReader.SKIP_DEBUG|ClassReader.SKIP_FRAMES);}
                for(var m:node.methods) for(var ins:m.instructions) {
                    if(ins instanceof MethodInsnNode x && (x.owner.startsWith("net/minecraft/") || x.owner.startsWith("net/minecraftforge/"))) {
                        if(!method(x.owner,x.name,x.desc,new HashSet<>())) throw new AssertionError("Missing method "+x.owner+"."+x.name+x.desc);
                        unique.add("method "+x.owner+"."+x.name+x.desc);
                    } else if(ins instanceof FieldInsnNode x && (x.owner.startsWith("net/minecraft/") || x.owner.startsWith("net/minecraftforge/"))) {
                        if(!field(x.owner,x.name,x.desc,new HashSet<>())) throw new AssertionError("Missing field "+x.owner+"."+x.name+":"+x.desc);
                        unique.add("field "+x.owner+"."+x.name+":"+x.desc);
                    }
                }
            }
        }
        try (var mod = new JarFile(args[2])) {
            for (String simple : List.of("LivingDamageMixin", "PlayerDamageMixin")) {
                var node = new ClassNode();
                try (var in = mod.getInputStream(mod.getJarEntry("org/serverhome/telemetry/forge/mixin/" + simple + ".class"))) { new ClassReader(in).accept(node, ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES); }
                for (var m : node.methods) for (var instruction : m.instructions) {
                    if (instruction instanceof MethodInsnNode call && call.owner.startsWith("org/serverhome/telemetry/forge/")) {
                        if (!method(call.owner, call.name, call.desc, new HashSet<>())) throw new AssertionError("Missing mod hook " + call.owner + "." + call.name + call.desc);
                        unique.add("mod hook " + call.owner + "." + call.name + call.desc);
                    }
                }
            }
        }
        for(String target:List.of("net/minecraft/world/entity/LivingEntity","net/minecraft/world/entity/player/Player")) {
            ClassNode n=read(target); String desc="(Lnet/minecraft/world/damagesource/DamageSource;F)V";
            var found=n.methods.stream().filter(m->m.name.equals("actuallyHurt") && m.desc.equals(desc)).findFirst();
            if(found.isEmpty()) throw new AssertionError("Missing declared Mixin target "+target);
            unique.add("declared mixin target "+target+".actuallyHurt"+desc);
            if(n.methods.stream().noneMatch(m->m.name.equals("<init>"))) throw new AssertionError("Missing constructor "+target);
            unique.add("constructor injection target "+target);
        }
        try (var mod = new JarFile(args[2])) {
            for (String simple : List.of("LivingDamageMixin", "PlayerDamageMixin")) {
                var entry = mod.getJarEntry("org/serverhome/telemetry/forge/mixin/" + simple + ".class");
                if (entry == null) throw new AssertionError("Missing mixin " + simple);
                var node = new ClassNode(); try (var in = mod.getInputStream(entry)) { new ClassReader(in).accept(node, ClassReader.SKIP_CODE | ClassReader.SKIP_DEBUG | ClassReader.SKIP_FRAMES); }
                int injectors = 0;
                for (var method : node.methods) if (method.visibleAnnotations != null)
                    for (var annotation : method.visibleAnnotations) if (annotation.desc.equals("Lorg/spongepowered/asm/mixin/injection/Inject;")) {
                        injectors++;
                        if (method.name.endsWith("$verifyLiving") || method.name.endsWith("$verifyPlayer")) {
                            if (!method.desc.equals("(Lorg/spongepowered/asm/mixin/injection/callback/CallbackInfo;)V")) throw new AssertionError("constructor handler descriptor");
                        } else if (!method.desc.equals("(Lnet/minecraft/world/damagesource/DamageSource;FLorg/spongepowered/asm/mixin/injection/callback/CallbackInfo;)V")) throw new AssertionError("damage handler descriptor");
                    }
                if (injectors != 3) throw new AssertionError("Expected three mixin injectors for " + simple + ", got " + injectors);
                unique.add("three injectors and descriptors " + simple);
            }
        }
        unique.forEach(System.out::println); System.out.println("VERIFIED " + unique.size() + " production Minecraft/Forge bindings and mixin checks");
        for(var j:jars) j.close();
    }
}
