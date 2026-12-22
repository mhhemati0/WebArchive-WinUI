cmake_minimum_required(VERSION 3.20)
project(ZimBridge LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)

# libzim is installed by vcpkg (see vcpkg.json). The vcpkg toolchain adds its
# install tree to CMAKE_PREFIX_PATH, so plain find_path/find_library work.
# For a hand-built libzim, pass -DCMAKE_PREFIX_PATH=<libzim install dir>.
find_path(LIBZIM_INCLUDE_DIR NAMES zim/archive.h REQUIRED)
find_library(LIBZIM_LIBRARY NAMES zim libzim REQUIRED)

add_library(ZimBridge SHARED zim_bridge.cpp zim_bridge.h)
target_compile_definitions(ZimBridge PRIVATE ZIMBRIDGE_BUILD)
target_include_directories(ZimBridge PRIVATE ${LIBZIM_INCLUDE_DIR})
target_link_libraries(ZimBridge PRIVATE ${LIBZIM_LIBRARY})

if(MSVC)
  target_compile_options(ZimBridge PRIVATE /utf-8 /EHsc /W3)
endif()
