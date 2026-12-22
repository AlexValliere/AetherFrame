// Posing and wetness for the character editor. See pose.cpp.
#pragma once
#include <iosfwd>
#include <string>

namespace pose {

extern void *g_actor;                   // the studio character, once she is ready
bool start();                           // when the engine loads
std::string posing(std::istream &in);   // the pose command
bool changed();                         // whether the pose changed since last asked
std::string bones();                    // main thread
int find(const char *bone);             // its number in the body's skeleton, or -1
std::string wetting(std::istream &in);  // the wet command

}
