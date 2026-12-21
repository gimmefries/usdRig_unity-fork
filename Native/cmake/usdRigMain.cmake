# usdRig main (.rigexec format 80 and later): the runtime from usdRig's own CMake.
#
# Included from CMakeLists.txt with USDRIG_SOURCE_DIR set; defines usdrig_runtime, a static
# library that holds everything rigexec_c needs, so rigexec_c.dll stays one self-contained file.
#
# usdRig's top-level CMakeLists.txt is added as a subdirectory (OpenUSD, tests, Python and Vulkan
# off; EXCLUDE_FROM_ALL), which defines its targets and generates the .rigexec FlatBuffers headers.
# rigexec_c then links static copies of those targets rather than the targets themselves:
#   - rigExecOpCore (the op registry and evaluator) is a SHARED library in usdRig, so linking it
#     would put a second dll beside rigexec_c.dll for Unity and Python to find;
#   - every installable usdRig target depends on rigexecSdkManifests, which fails when usdRig is
#     not the top-level project (its FlatBuffers codegen writes under ${CMAKE_BINARY_DIR}, its
#     manifest export accepts only its own ${CMAKE_CURRENT_BINARY_DIR}).
# A copy takes the original's sources, include directories, definitions, options (the exact-FP
# /fp:precise among them) and links, so re-pinning usdRig needs no source list here. Anything
# the copy does not understand stops the configure, naming it.
#
# Build-time needs beyond a C++17 compiler: flatc of the exact FlatBuffers release usdRig vendors
# (it generates the .rigexec headers). usdRig takes it from -DRIGEXEC_FLATC=<flatc>, else a
# matching flatc on PATH, else it fetches the FlatBuffers sources from GitHub and builds flatc
# (-DRIGEXEC_FLATBUFFERS_SOURCE_DIR=<checkout> builds it from a local checkout instead).
# No OpenUSD and no Python.

# usdRig's options, as normal variables so that option() keeps them (policy CMP0077) and a
# -D on the command line still wins over these defaults.
foreach(_usdrig_off RIGEXEC_WITH_USD RIGEXEC_BUILD_TESTS RIGEXEC_BUILD_PYTHON
        RIGEXEC_BUILD_USDNOODLES RIGEXEC_WITH_VULKAN RIGEXEC_BUILD_VIEWER_LAUNCHER
        RIGEXEC_FAST_BUILD)
    if (NOT DEFINED ${_usdrig_off})
        set(${_usdrig_off} OFF)
    endif()
endforeach()

# Say up front where flatc will come from: with neither flatc nor a FlatBuffers checkout given,
# usdRig's CMake clones FlatBuffers from GitHub during the build, which an offline machine
# cannot do (the build would then stop at that clone with git's own error).
if (NOT RIGEXEC_FLATC AND NOT RIGEXEC_FLATBUFFERS_SOURCE_DIR)
    find_program(_usdrig_flatc_on_path flatc)
    if (NOT _usdrig_flatc_on_path)
        message(STATUS "flatc: none given and none on PATH; the build clones FlatBuffers from "
            "GitHub and builds flatc (needs git and network). Offline, pass "
            "-DRIGEXEC_FLATC=<flatc 25.12.19> or -DRIGEXEC_FLATBUFFERS_SOURCE_DIR=<FlatBuffers "
            "v25.12.19 checkout>.")
    endif()
    unset(_usdrig_flatc_on_path CACHE)
endif()

add_subdirectory("${USDRIG_SOURCE_DIR}" "${CMAKE_CURRENT_BINARY_DIR}/usdRig" EXCLUDE_FROM_ALL)

# The usdRig targets rigexec_c rests on: the runtime, and the built-in type and op libraries its
# op nodes run through (rigExecBuiltins: RigExecBuiltinRegistrations(), handed to Open). Their
# link closure is copied.
set(_usdrig_roots rigExecRuntime rigExecBuiltins)

# Targets whose copies are made, in discovery order; each copy is usdrig_copy_<name>.
set(_usdrig_copied "")

# The copy's name for a link item, in ${out}: a usdRig target's copy, an item that is not a
# usdRig target unchanged (Threads::Threads, a system library), $<LINK_ONLY:x> with x mapped.
function(_usdrig_map_link item out)
    if (item MATCHES "^\\$<LINK_ONLY:(.+)>$")
        _usdrig_map_link("${CMAKE_MATCH_1}" _inner)
        set(${out} "$<LINK_ONLY:${_inner}>" PARENT_SCOPE)
        return()
    endif()
    if (item MATCHES "^rigExec::(.+)$")
        set(item "${CMAKE_MATCH_1}")
    endif()
    if (TARGET "${item}")
        get_target_property(_dir "${item}" SOURCE_DIR)
        get_target_property(_imported "${item}" IMPORTED)
        if (_dir STREQUAL USDRIG_SOURCE_DIR AND NOT _imported)
            set(${out} "usdrig_copy_${item}" PARENT_SCOPE)
            return()
        endif()
    elseif (item MATCHES "[<>$]")
        message(FATAL_ERROR "usdRigMain.cmake: cannot copy the link item '${item}'")
    endif()
    set(${out} "${item}" PARENT_SCOPE)
endfunction()

function(_usdrig_copy name)
    if (name IN_LIST _usdrig_copied)
        return()
    endif()
    # Recorded before the links are walked (a cycle stops here) and handed back up at the end.
    list(APPEND _usdrig_copied ${name})
    get_target_property(_type ${name} TYPE)
    set(_copy "usdrig_copy_${name}")
    if (_type STREQUAL "INTERFACE_LIBRARY")
        add_library(${_copy} INTERFACE)
        set(_scope INTERFACE)
    elseif (_type STREQUAL "STATIC_LIBRARY" OR _type STREQUAL "SHARED_LIBRARY")
        get_target_property(_sources ${name} SOURCES)
        set(_absolute "")
        foreach(_source IN LISTS _sources)
            if (_source MATCHES "[<>$]")
                message(FATAL_ERROR "usdRigMain.cmake: ${name} has a generated source entry '${_source}'")
            endif()
            cmake_path(ABSOLUTE_PATH _source BASE_DIRECTORY "${USDRIG_SOURCE_DIR}" NORMALIZE)
            list(APPEND _absolute "${_source}")
        endforeach()
        add_library(${_copy} STATIC ${_absolute})
        set_target_properties(${_copy} PROPERTIES POSITION_INDEPENDENT_CODE ON FOLDER usdRig)
        foreach(_property INCLUDE_DIRECTORIES COMPILE_DEFINITIONS COMPILE_OPTIONS COMPILE_FEATURES)
            get_target_property(_value ${name} ${_property})
            if (_value)
                set_property(TARGET ${_copy} PROPERTY ${_property} "${_value}")
            endif()
        endforeach()
        set(_scope PRIVATE)
    else()
        message(FATAL_ERROR "usdRigMain.cmake: cannot copy ${name}, a ${_type}")
    endif()
    foreach(_property INTERFACE_INCLUDE_DIRECTORIES INTERFACE_COMPILE_DEFINITIONS
            INTERFACE_COMPILE_OPTIONS INTERFACE_COMPILE_FEATURES)
        get_target_property(_value ${name} ${_property})
        if (_value)
            set_property(TARGET ${_copy} PROPERTY ${_property} "${_value}")
        endif()
    endforeach()
    # A static copy links nothing itself; what the original links (privately or not) becomes the
    # copy's link interface, so rigexec_c.dll gets all of it. Usage requirements follow as well.
    set(_links "")
    foreach(_property LINK_LIBRARIES INTERFACE_LINK_LIBRARIES)
        get_target_property(_value ${name} ${_property})
        if (_value)
            list(APPEND _links ${_value})
        endif()
    endforeach()
    list(REMOVE_DUPLICATES _links)
    foreach(_item IN LISTS _links)
        _usdrig_map_link("${_item}" _mapped)
        if (_mapped MATCHES "usdrig_copy_([A-Za-z0-9_]+)")
            _usdrig_copy(${CMAKE_MATCH_1})
        endif()
        if (_scope STREQUAL "INTERFACE")
            target_link_libraries(${_copy} INTERFACE ${_mapped})
        else()
            target_link_libraries(${_copy} PUBLIC ${_mapped})
        endif()
    endforeach()
    # Build-order dependencies the original declares (the FlatBuffers headers), except the SDK
    # manifest export, which only an install needs.
    get_target_property(_depends ${name} MANUALLY_ADDED_DEPENDENCIES)
    if (_depends)
        list(REMOVE_ITEM _depends rigexecSdkManifests)
        if (_depends)
            add_dependencies(${_copy} ${_depends})
        endif()
    endif()
    set(_usdrig_copied ${_usdrig_copied} PARENT_SCOPE)
endfunction()

foreach(_root IN LISTS _usdrig_roots)
    _usdrig_copy(${_root})
endforeach()
list(JOIN _usdrig_copied ", " _usdrig_copied_text)
message(STATUS "usdRig targets compiled into rigexec_c: ${_usdrig_copied_text}")

add_library(usdrig_runtime INTERFACE)
foreach(_root IN LISTS _usdrig_roots)
    target_link_libraries(usdrig_runtime INTERFACE usdrig_copy_${_root})
endforeach()
