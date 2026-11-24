/* Z180 Studio example (SC126 and aZ80): console output from C, started from SCM with  g 8000 */
#include <stdio.h>
#include "scm.h"

int counter;

int main(void)
{
    int i;

    printf("Hello from C on the " SCM_SYSTEM "\n");
    for (i = 0; i < 3; i++) {
        counter += i;
        printf("counter = %d\n", counter);
    }
    return 0;   /* back to the SCM prompt */
}
