// Use the same GLFW binary and core context requested by the Minecraft client.
#include <dlfcn.h>
#include <stdio.h>
#include <stdlib.h>

int main(int argc, char **argv) {
    if (argc != 2) return 2;
    void *lib = dlopen(argv[1], RTLD_NOW);
    if (!lib) { fprintf(stderr, "GLFW library load failed: %s\n", dlerror()); return 2; }
    int (*init)(void) = dlsym(lib, "glfwInit");
    void (*hint)(int, int) = dlsym(lib, "glfwWindowHint");
    void *(*window)(int, int, const char*, void*, void*) = dlsym(lib, "glfwCreateWindow");
    int (*error)(const char**) = dlsym(lib, "glfwGetError");
    void (*terminate)(void) = dlsym(lib, "glfwTerminate");
    if (!init || !hint || !window || !error || !terminate) return 2;
    if (init()) {
        hint(0x00022002, 3); // GLFW_CONTEXT_VERSION_MAJOR
        hint(0x00022003, 2); // GLFW_CONTEXT_VERSION_MINOR
        hint(0x00022006, 1); // GLFW_OPENGL_FORWARD_COMPAT
        hint(0x00022008, 0x00032001); // GLFW_OPENGL_CORE_PROFILE
        hint(0x00020004, 0); // GLFW_VISIBLE
        if (window(64,64,"CIE graphics check",NULL,NULL)) { terminate(); return 0; }
    }
    const char *message = NULL;
    int code = error(&message);
    fprintf(stderr, "Native GLFW check 0x%x: %s\n", code, message ? message : "(no detail)");
    terminate();
    // Only skip rendering on a runner that independently demonstrated missing graphics support.
    return code == 0x10006 || code == 0x10007 || code == 0x10009 ? 77 : 2;
}
