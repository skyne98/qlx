#include <vector>
template <typename T>
class Wrapper {
public:
    int get() const { return v; }
private:
    int v = 0;
};
