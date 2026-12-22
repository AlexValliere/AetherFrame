#pragma once

// Benchmark v1.1 creates the main and transparent normals together. Other workers
// load textures concurrently. Track only this thread's sequence on one device.
class NormalTargets {
    void *device = nullptr;
    unsigned step = 0;
public:
    // Return 1 or 2 for the matching normal target, zero for everything else.
    int next(void *owner, int mips, unsigned format, unsigned flags, int kind) {
        if (owner != device) {
            device = owner;
            step = 0;
        }
        if (!device || mips != 1 || kind != 3) {
            step = 0;
            return 0;
        }

        // Two ordinary depth targets, then three with the extra depth flag.
        // An isolated depth target later in the frame must never arm the pair.
        if (format == 0x8250 && flags == 8) {
            step = step == 1 || step == 2 ? 2 : 1;
        } else if (format == 0x8250 && flags == 0x200008 && step >= 2 && step < 5) {
            ++step;
        } else if (step >= 5 && format == 0x1450 && flags == 0x100008) {
            int role = step == 5 ? 1 : 2;
            step = role == 1 ? 6 : 0;
            return role;
        } else {
            step = 0;
        }
        return 0;
    }
};
