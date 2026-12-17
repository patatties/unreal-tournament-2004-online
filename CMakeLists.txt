cmake_minimum_required(VERSION 3.21)
project(ut2004vfs CXX C)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

if(MSVC)
    add_compile_options(/W3 /MP /utf-8 /EHsc)
    add_compile_definitions(UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX _CRT_SECURE_NO_WARNINGS)
    set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
endif()

add_library(ut2004vfs SHARED src/Vfs/dllmain.cpp src/Vfs/vfs.cpp src/Vfs/hooks.cpp)
target_include_directories(ut2004vfs PRIVATE src/Vfs)
target_link_libraries(ut2004vfs PRIVATE kernel32)
set_target_properties(ut2004vfs PROPERTIES OUTPUT_NAME "ut2004vfs" PREFIX "" SUFFIX ".dll")
