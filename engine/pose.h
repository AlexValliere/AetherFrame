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
std::string snapshot(float seconds, float length, int motion);  // the pictured pose, after physics
int find(const char *bone);             // its number in the body's skeleton, or -1
std::string heading(const std::string &part);       // turn of her hips or chest since rest, in degrees about the vertical. Main thread
bool carry(const char *bone, float (&point)[3]);    // moves a point of the resting model to where the bone has taken it. False without that bone. Main thread
float tall();                                      // how much taller she is than her bones say, 1 for the middle of the slider
bool carryBack(const char *bone, float (&way)[3]);  // the way that such a point has to go in the resting model, to go this way where the bone has taken it
std::string wetting(std::istream &in);  // the wet command

}
