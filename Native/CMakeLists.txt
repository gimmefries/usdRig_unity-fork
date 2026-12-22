cmake_minimum_required(VERSION 3.26)

# One version for the package and the library: the package's package.json. rxc_version() reports it.
set(_package_json "${CMAKE_CURRENT_SOURCE_DIR}/../Packages/com.usdcharacter.rigexec/package.json")
file(READ "${_package_json}" _package)
string(JSON _package_version GET "${_package}" version)
set_property(DIRECTORY APPEND PROPERTY CMAKE_CONFIGURE_DEPENDS "${_package_json}")
project(rigexec_c VERSION ${_package_version} LANGUAGES C CXX)

# usdRig's USD-free playback runtime, built from a usdRig checkout and wrapped in a flat C API
# (rigexec_c) that Unity loads through P/Invoke. No OpenUSD headers or libraries are involved.
#
# Built against usdRig main (.rigexec format 80 and later) through usdRig's own CMake
# (cmake/usdRigMain.cmake). usdRig v0.2.0 (format 32) is not supported: its files fail to open,
# naming their format, and are baked again.

# Where usdRig is: -DUSDRIG_SOURCE_DIR=<checkout>, else third_party/usdRig of the repository holding
# this folder (when it is there), else a usdRig checkout beside that repository (../usdRig from its root).
set(_usdrig_vendored "${CMAKE_CURRENT_SOURCE_DIR}/../../third_party/usdRig")
set(_usdrig_beside "${CMAKE_CURRENT_SOURCE_DIR}/../../usdRig")
if (EXISTS "${_usdrig_vendored}/libs/rigExecRuntime/runtime.h")
    set(_usdrig_default "${_usdrig_vendored}")
else()
    set(_usdrig_default "${_usdrig_beside}")
endif()
set(USDRIG_SOURCE_DIR "${_usdrig_default}" CACHE PATH "usdRig checkout (the commit this library is pinned to)")
get_filename_component(USDRIG_SOURCE_DIR "${USDRIG_SOURCE_DIR}" ABSOLUTE)
if (NOT EXISTS "${USDRIG_SOURCE_DIR}/libs/rigExecRuntime/runtime.h")
    get_filename_component(_vendored "${_usdrig_vendored}" ABSOLUTE)
    get_filename_component(_beside "${_usdrig_beside}" ABSOLUTE)
    message(FATAL_ERROR "usdRig sources not found at ${USDRIG_SOURCE_DIR}. Clone usdRig beside the "
        "repository that holds this folder (${_beside}), or point at a checkout with "
        "-DUSDRIG_SOURCE_DIR=<path to usdRig>. (Looked first at ${_vendored}.)")
endif()

# usdRig main has the op core's evaluation library (libs/rigExecEvalCore); v0.2.0 did not.
if (NOT EXISTS "${USDRIG_SOURCE_DIR}/libs/rigExecEvalCore/kinds.cpp")
    message(FATAL_ERROR "${USDRIG_SOURCE_DIR} is not usdRig main (no libs/rigExecEvalCore): this "
        "library builds against usdRig main only (.rigexec format 80 and later)")
endif()
message(STATUS "usdRig sources: ${USDRIG_SOURCE_DIR}")

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
if (NOT CMAKE_BUILD_TYPE AND NOT CMAKE_CONFIGURATION_TYPES)
    set(CMAKE_BUILD_TYPE Release)
endif()

find_package(Threads REQUIRED)

# Recorded in rxc_usdrig_commit() (the full hash) and rxc_version() (its first seven characters) so
# a built library says which usdRig it plays. -DUSDRIG_COMMIT=<hash> names it for sources that are
# not a git checkout (an extracted archive); left at "unknown" otherwise.
set(USDRIG_COMMIT "" CACHE STRING "usdRig commit of USDRIG_SOURCE_DIR, when it is not a git checkout")
set(_usdrig_commit_found "${USDRIG_COMMIT}")
find_package(Git QUIET)
if (NOT _usdrig_commit_found AND Git_FOUND)
    execute_process(COMMAND "${GIT_EXECUTABLE}" -C "${USDRIG_SOURCE_DIR}" rev-parse HEAD
        OUTPUT_VARIABLE _usdrig_commit OUTPUT_STRIP_TRAILING_WHITESPACE
        RESULT_VARIABLE _usdrig_commit_result ERROR_QUIET)
    if (_usdrig_commit_result EQUAL 0 AND _usdrig_commit)
        set(_usdrig_commit_found "${_usdrig_commit}")
    endif()
endif()
if (NOT _usdrig_commit_found)
    set(_usdrig_commit_found "unknown")
endif()
string(SUBSTRING "${_usdrig_commit_found}" 0 7 _usdrig_commit_short)
message(STATUS "usdRig commit: ${_usdrig_commit_found}")

# SOURCE.txt pins the commit the library and the example's files are made from. Another commit builds
# (that is how the pin is moved), but its library refuses files made with the pinned one.
file(STRINGS "${CMAKE_CURRENT_SOURCE_DIR}/SOURCE.txt" _usdrig_pin REGEX "^usdRig commit: [0-9a-f]+")
string(REGEX REPLACE "^usdRig commit: ([0-9a-f]+).*" "\\1" _usdrig_pin "${_usdrig_pin}")
if (NOT _usdrig_commit_found STREQUAL _usdrig_pin)
    message(WARNING "usdRig is at ${_usdrig_commit_found}, and SOURCE.txt pins ${_usdrig_pin}: the library built "
        "here will refuse character files made with the pinned usdRig, the example's among them")
endif()

# --- the runtime: usdrig_runtime ----------------------------------------------------------------
include("${CMAKE_CURRENT_SOURCE_DIR}/cmake/usdRigMain.cmake")

# --- the C API ----------------------------------------------------------------------------------
add_library(rigexec_c SHARED src/rigexec_c.cpp include/rigexec_c.h)
target_include_directories(rigexec_c PUBLIC include)
target_compile_definitions(rigexec_c PRIVATE RIGEXEC_C_BUILD RIGEXEC_C_VERSION="${rigexec_c_VERSION}"
    RIGEXEC_C_USDRIG_COMMIT="${_usdrig_commit_found}" RIGEXEC_C_USDRIG_COMMIT_SHORT="${_usdrig_commit_short}")
target_link_libraries(rigexec_c PRIVATE usdrig_runtime)
if (MSVC)
    target_compile_options(rigexec_c PRIVATE /permissive- /W3 /fp:precise)
endif()

# --- console tool used by the parity checks -------------------------------------------------------
add_executable(rigexec_dump tools/rigexec_dump.c)
target_link_libraries(rigexec_dump PRIVATE rigexec_c)
