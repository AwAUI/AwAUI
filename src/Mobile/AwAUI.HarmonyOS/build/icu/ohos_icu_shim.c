/*
 * AwAUI HarmonyOS NEXT / OpenHarmony System ICU Shim for .NET 10
 *
 * .NET 10's libSystem.Globalization.Native.a dynamically loads libicuuc.so and
 * libicui18n.so and resolves 108 unversioned ICU C symbols. OpenHarmony's
 * system NDK library (libicu.so) exports 80 of those 108 symbols directly.
 *
 * This zero-data-overhead shim implements the remaining 28 ICU C symbols on
 * top of OpenHarmony's public libicu.so, allowing libicuuc.so and libicui18n.so
 * to be tiny (~16 KB) shared libraries with DT_NEEDED libicu.so and zero
 * duplicated CLDR/ICU data files.
 *
 * Compiles cleanly with zero external ICU header dependencies.
 */

#include <ctype.h>
#include <stddef.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>

#if defined(__GNUC__) || defined(__clang__)
#define OHOS_ICU_EXPORT __attribute__((visibility("default")))
#else
#define OHOS_ICU_EXPORT
#endif

/* Standard ICU C ABI primitive types */
typedef uint16_t UChar;
typedef int8_t UBool;
typedef int32_t UErrorCode;
typedef uint8_t UVersionInfo[4];

typedef struct UCollator UCollator;
typedef struct UCollationElements UCollationElements;
typedef struct UBreakIterator UBreakIterator;
typedef struct UStringSearch UStringSearch;
typedef struct UDateTimePatternGenerator UDateTimePatternGenerator;
typedef struct UResourceBundle UResourceBundle;

/* Standard ICU UErrorCode values (matches OpenHarmony unicode/utypes.h) */
enum {
    U_SAFECLONE_ALLOCATED_WARNING = -126,
    U_STRING_NOT_TERMINATED_WARNING = -124,
    U_ZERO_ERROR = 0,
    U_ILLEGAL_ARGUMENT_ERROR = 1,
    U_MISSING_RESOURCE_ERROR = 2,
    U_MEMORY_ALLOCATION_ERROR = 7,
    U_BUFFER_OVERFLOW_ERROR = 15
};

/* Standard ICU constants */
enum {
    UCOL_EQUAL = 0,
    UCOL_NULLORDER = -1,
    USEARCH_DONE = -1
};

typedef enum {
    UCURR_SYMBOL_NAME = 0,
    UCURR_LONG_NAME = 1,
    UCURR_NARROW_SYMBOL_NAME = 2,
    UCURR_FORMAL_SYMBOL_NAME = 3,
    UCURR_VARIANT_SYMBOL_NAME = 4
} UCurrNameStyle;

typedef enum {
    UMS_SI = 0,
    UMS_US = 1,
    UMS_UK = 2,
    UMS_LIMIT = 3
} UMeasurementSystem;

#define U_FAILURE(x) ((x) > U_ZERO_ERROR)
#define U_SUCCESS(x) ((x) <= U_ZERO_ERROR)

/* Symbols imported from OpenHarmony's system libicu.so */
extern void u_getVersion(UVersionInfo versionArray);
extern UCollator* ucol_clone(const UCollator* coll, UErrorCode* status);
extern int32_t ucol_strcoll(
    const UCollator* coll,
    const UChar* source,
    int32_t sourceLength,
    const UChar* target,
    int32_t targetLength);
extern int32_t uloc_getCountry(
    const char* localeID,
    char* country,
    int32_t countryCapacity,
    UErrorCode* err);
extern int32_t uloc_getLanguage(
    const char* localeID,
    char* language,
    int32_t languageCapacity,
    UErrorCode* err);
extern int32_t uloc_getBaseName(
    const char* localeID,
    char* name,
    int32_t nameCapacity,
    UErrorCode* err);

/* ========================================================================= */
/* Internal Helpers                                                          */
/* ========================================================================= */

static int32_t ohos_utf16_len(const UChar* s) {
    int32_t len = 0;
    if (!s) {
        return 0;
    }
    while (s[len] != 0) {
        ++len;
    }
    return len;
}

static int32_t ohos_write_uchar_output(
    const UChar* src,
    int32_t srcLen,
    UChar* dest,
    int32_t destCapacity,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return 0;
    }
    if (destCapacity < 0 || (dest == NULL && destCapacity > 0)) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return 0;
    }
    if (srcLen > destCapacity) {
        *status = U_BUFFER_OVERFLOW_ERROR;
        return srcLen;
    }
    if (dest != NULL && src != NULL && srcLen > 0) {
        memcpy(dest, src, (size_t)srcLen * sizeof(UChar));
    }
    if (srcLen < destCapacity) {
        if (dest != NULL) {
            dest[srcLen] = 0;
        }
    } else {
        *status = U_STRING_NOT_TERMINATED_WARNING;
    }
    return srcLen;
}

static int32_t ohos_write_ascii_to_uchar(
    const char* ascii,
    UChar* dest,
    int32_t destCapacity,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return 0;
    }
    if (destCapacity < 0 || (dest == NULL && destCapacity > 0)) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return 0;
    }
    int32_t len = ascii ? (int32_t)strlen(ascii) : 0;
    if (len > destCapacity) {
        *status = U_BUFFER_OVERFLOW_ERROR;
        return len;
    }
    for (int32_t i = 0; i < len; ++i) {
        dest[i] = (UChar)(unsigned char)ascii[i];
    }
    if (len < destCapacity) {
        if (dest != NULL) {
            dest[len] = 0;
        }
    } else {
        *status = U_STRING_NOT_TERMINATED_WARNING;
    }
    return len;
}

#define OHOS_UCHAR_LIT_LEN(arr) ((int32_t)((sizeof(arr) / sizeof((arr)[0])) - 1))
#define OHOS_CC2(a, b)          (((uint32_t)(unsigned char)(a) << 8) | (uint32_t)(unsigned char)(b))
#define OHOS_CC3(a, b, c)       (((uint32_t)(unsigned char)(a) << 16) | ((uint32_t)(unsigned char)(b) << 8) | (uint32_t)(unsigned char)(c))

static uint32_t ohos_pack_upper2(const char* s) {
    if (!s || s[0] == '\0' || s[1] == '\0' || s[2] != '\0') {
        return 0;
    }
    return OHOS_CC2(toupper((unsigned char)s[0]), toupper((unsigned char)s[1]));
}

static int ohos_ascii_ieq(const char* a, const char* b) {
    if (!a || !b) {
        return 0;
    }
    while (*a && *b) {
        if (toupper((unsigned char)*a) != toupper((unsigned char)*b)) {
            return 0;
        }
        ++a;
        ++b;
    }
    return *a == '\0' && *b == '\0';
}

static void ohos_extract_locale_parts(
    const char* locale,
    char langOut[16],
    char countryOut[16]) {
    langOut[0] = '\0';
    countryOut[0] = '\0';
    if (!locale || locale[0] == '\0') {
        return;
    }

    UErrorCode err = U_ZERO_ERROR;
    int32_t lLen = uloc_getLanguage(locale, langOut, 15, &err);
    if (U_FAILURE(err) || lLen < 0) {
        langOut[0] = '\0';
    } else {
        langOut[lLen < 15 ? lLen : 15] = '\0';
    }

    err = U_ZERO_ERROR;
    int32_t cLen = uloc_getCountry(locale, countryOut, 15, &err);
    if (U_FAILURE(err) || cLen < 0) {
        countryOut[0] = '\0';
    } else {
        countryOut[cLen < 15 ? cLen : 15] = '\0';
    }

    /* Infer default region from language / script if region was omitted */
    if (countryOut[0] == '\0' && langOut[0] != '\0') {
        if (ohos_ascii_ieq(langOut, "zh")) {
            char base[64];
            err = U_ZERO_ERROR;
            int32_t bLen = uloc_getBaseName(locale, base, (int32_t)sizeof(base) - 1, &err);
            if (U_SUCCESS(err) && bLen > 0) {
                base[bLen < (int32_t)sizeof(base) - 1 ? bLen : (int32_t)sizeof(base) - 1] = '\0';
                if (strstr(base, "Hant") != NULL) {
                    strcpy(countryOut, "TW");
                } else {
                    strcpy(countryOut, "CN");
                }
            } else {
                strcpy(countryOut, "CN");
            }
        } else if (ohos_ascii_ieq(langOut, "en")) {
            strcpy(countryOut, "US");
        } else if (ohos_ascii_ieq(langOut, "ja")) {
            strcpy(countryOut, "JP");
        } else if (ohos_ascii_ieq(langOut, "ko")) {
            strcpy(countryOut, "KR");
        } else if (ohos_ascii_ieq(langOut, "de")) {
            strcpy(countryOut, "DE");
        } else if (ohos_ascii_ieq(langOut, "fr")) {
            strcpy(countryOut, "FR");
        } else if (ohos_ascii_ieq(langOut, "it")) {
            strcpy(countryOut, "IT");
        } else if (ohos_ascii_ieq(langOut, "es")) {
            strcpy(countryOut, "ES");
        } else if (ohos_ascii_ieq(langOut, "nl")) {
            strcpy(countryOut, "NL");
        } else if (ohos_ascii_ieq(langOut, "pt")) {
            strcpy(countryOut, "BR");
        } else if (ohos_ascii_ieq(langOut, "ru")) {
            strcpy(countryOut, "RU");
        } else if (ohos_ascii_ieq(langOut, "hi")) {
            strcpy(countryOut, "IN");
        } else if (ohos_ascii_ieq(langOut, "sv")) {
            strcpy(countryOut, "SE");
        } else if (ohos_ascii_ieq(langOut, "nb") || ohos_ascii_ieq(langOut, "nn") || ohos_ascii_ieq(langOut, "no")) {
            strcpy(countryOut, "NO");
        } else if (ohos_ascii_ieq(langOut, "da")) {
            strcpy(countryOut, "DK");
        } else if (ohos_ascii_ieq(langOut, "tr")) {
            strcpy(countryOut, "TR");
        } else if (ohos_ascii_ieq(langOut, "ar")) {
            strcpy(countryOut, "SA");
        } else if (ohos_ascii_ieq(langOut, "fi")) {
            strcpy(countryOut, "FI");
        } else if (ohos_ascii_ieq(langOut, "el")) {
            strcpy(countryOut, "GR");
        }
    }
}

static int ohos_is_trail_surrogate_pair(const UChar* text, int32_t idx) {
    return idx > 0 &&
           (text[idx] >= 0xDC00 && text[idx] <= 0xDFFF) &&
           (text[idx - 1] >= 0xD800 && text[idx - 1] <= 0xDBFF);
}

/* ========================================================================= */
/* 1-2. String widening helpers: u_charsToUChars, u_uastrncpy                */
/* ========================================================================= */

OHOS_ICU_EXPORT void u_charsToUChars(const char* cs, UChar* us, int32_t length) {
    if (!cs || !us || length <= 0) {
        return;
    }
    for (int32_t i = 0; i < length; ++i) {
        us[i] = (UChar)(unsigned char)cs[i];
    }
}

OHOS_ICU_EXPORT UChar* u_uastrncpy(UChar* ucs1, const char* s2, int32_t n) {
    if (!ucs1 || n <= 0) {
        return ucs1;
    }
    int32_t i = 0;
    if (s2) {
        while (i < n && s2[i] != '\0') {
            ucs1[i] = (UChar)(unsigned char)s2[i];
            ++i;
        }
    }
    while (i < n) {
        ucs1[i] = 0;
        ++i;
    }
    return ucs1;
}

/* ========================================================================= */
/* 3-4. Collator helpers: ucol_safeClone, ucol_getVersion                    */
/* ========================================================================= */

OHOS_ICU_EXPORT UCollator* ucol_safeClone(
    const UCollator* coll,
    void* stackBuffer,
    int32_t* pBufferSize,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return NULL;
    }
    if (!coll) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return NULL;
    }
    if (pBufferSize != NULL && *pBufferSize == 0) {
        /* Preflight buffer size query */
        *pBufferSize = 1;
        return NULL;
    }

    UCollator* cloned = ucol_clone(coll, status);
    if (cloned != NULL && U_SUCCESS(*status) && stackBuffer != NULL && pBufferSize != NULL && *pBufferSize > 0) {
        *status = U_SAFECLONE_ALLOCATED_WARNING;
    }
    return cloned;
}

OHOS_ICU_EXPORT void ucol_getVersion(const UCollator* coll, UVersionInfo info) {
    (void)coll;
    if (!info) {
        return;
    }
    u_getVersion(info);
}

/* ========================================================================= */
/* 5-9. Collation element iterator: ucol_{open,close}Elements, getOffset,    */
/*      next, previous                                                       */
/* ========================================================================= */

struct UCollationElements {
    const UCollator* coll;
    UChar* text;
    int32_t length;
    int32_t offset;
};

OHOS_ICU_EXPORT UCollationElements* ucol_openElements(
    const UCollator* coll,
    const UChar* text,
    int32_t textLength,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return NULL;
    }
    if (textLength < 0) {
        textLength = ohos_utf16_len(text);
    }

    UCollationElements* elems = (UCollationElements*)calloc(1, sizeof(UCollationElements));
    if (!elems) {
        *status = U_MEMORY_ALLOCATION_ERROR;
        return NULL;
    }
    elems->coll = coll;
    elems->length = textLength;
    elems->offset = 0;

    if (textLength > 0 && text != NULL) {
        elems->text = (UChar*)malloc((size_t)textLength * sizeof(UChar));
        if (!elems->text) {
            free(elems);
            *status = U_MEMORY_ALLOCATION_ERROR;
            return NULL;
        }
        memcpy(elems->text, text, (size_t)textLength * sizeof(UChar));
    }

    return elems;
}

OHOS_ICU_EXPORT void ucol_closeElements(UCollationElements* elems) {
    if (!elems) {
        return;
    }
    free(elems->text);
    free(elems);
}

OHOS_ICU_EXPORT int32_t ucol_getOffset(const UCollationElements* elems) {
    if (!elems) {
        return 0;
    }
    return elems->offset;
}

OHOS_ICU_EXPORT int32_t ucol_next(UCollationElements* elems, UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return UCOL_NULLORDER;
    }
    if (!elems || !elems->text || elems->offset >= elems->length) {
        return UCOL_NULLORDER;
    }
    uint32_t ch = (uint32_t)elems->text[elems->offset++];
    /* Primary weight in upper 16 bits; low 16 bits 0 so value is never UCOL_NULLORDER (-1) */
    return (int32_t)(ch << 16);
}

OHOS_ICU_EXPORT int32_t ucol_previous(UCollationElements* elems, UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return UCOL_NULLORDER;
    }
    if (!elems || !elems->text || elems->offset <= 0) {
        return UCOL_NULLORDER;
    }
    uint32_t ch = (uint32_t)elems->text[--elems->offset];
    return (int32_t)(ch << 16);
}

/* ========================================================================= */
/* 10-17. Collator-aware string search: usearch_*                            */
/* ========================================================================= */

struct UStringSearch {
    const UCollator* collator;
    UBreakIterator* breakiter;
    const UChar* pattern;
    int32_t patternLength;
    const UChar* text;
    int32_t textLength;
    int32_t matchedStart;
    int32_t matchedLength;
};

static int ohos_window_matches(
    const UCollator* coll,
    const UChar* slice,
    int32_t sliceLen,
    const UChar* pattern,
    int32_t patLen) {
    if (sliceLen == patLen && memcmp(slice, pattern, (size_t)patLen * sizeof(UChar)) == 0) {
        return 1;
    }
    if (coll != NULL) {
        return ucol_strcoll(coll, slice, sliceLen, pattern, patLen) == UCOL_EQUAL;
    }
    return 0;
}

OHOS_ICU_EXPORT UStringSearch* usearch_openFromCollator(
    const UChar* pattern,
    int32_t patternLength,
    const UChar* text,
    int32_t textLength,
    const UCollator* collator,
    UBreakIterator* breakiter,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return NULL;
    }
    if (!pattern || !text || !collator) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return NULL;
    }

    int32_t pLen = patternLength < 0 ? ohos_utf16_len(pattern) : patternLength;
    int32_t tLen = textLength < 0 ? ohos_utf16_len(text) : textLength;

    UStringSearch* search = (UStringSearch*)calloc(1, sizeof(UStringSearch));
    if (!search) {
        *status = U_MEMORY_ALLOCATION_ERROR;
        return NULL;
    }
    search->collator = collator;
    search->breakiter = breakiter;
    search->pattern = pattern;
    search->patternLength = pLen;
    search->text = text;
    search->textLength = tLen;
    search->matchedStart = USEARCH_DONE;
    search->matchedLength = 0;
    return search;
}

OHOS_ICU_EXPORT void usearch_close(UStringSearch* searchiter) {
    free(searchiter);
}

OHOS_ICU_EXPORT void usearch_setText(
    UStringSearch* strsrch,
    const UChar* text,
    int32_t textLength,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return;
    }
    if (!strsrch || !text) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return;
    }
    strsrch->text = text;
    strsrch->textLength = textLength < 0 ? ohos_utf16_len(text) : textLength;
    strsrch->matchedStart = USEARCH_DONE;
    strsrch->matchedLength = 0;
}

OHOS_ICU_EXPORT void usearch_setPattern(
    UStringSearch* strsrch,
    const UChar* pattern,
    int32_t patternLength,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return;
    }
    if (!strsrch || !pattern) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return;
    }
    strsrch->pattern = pattern;
    strsrch->patternLength = patternLength < 0 ? ohos_utf16_len(pattern) : patternLength;
    strsrch->matchedStart = USEARCH_DONE;
    strsrch->matchedLength = 0;
}

OHOS_ICU_EXPORT int32_t usearch_first(UStringSearch* strsrch, UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return USEARCH_DONE;
    }
    if (!strsrch || !strsrch->text || !strsrch->pattern) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return USEARCH_DONE;
    }

    int32_t patLen = strsrch->patternLength;
    int32_t textLen = strsrch->textLength;
    if (patLen == 0) {
        strsrch->matchedStart = 0;
        strsrch->matchedLength = 0;
        return 0;
    }
    if (patLen > textLen) {
        strsrch->matchedStart = USEARCH_DONE;
        strsrch->matchedLength = 0;
        return USEARCH_DONE;
    }

    for (int32_t i = 0; i <= textLen - patLen; ++i) {
        if (ohos_is_trail_surrogate_pair(strsrch->text, i)) {
            continue;
        }
        if (ohos_window_matches(strsrch->collator, strsrch->text + i, patLen, strsrch->pattern, patLen)) {
            strsrch->matchedStart = i;
            strsrch->matchedLength = patLen;
            return i;
        }
    }

    strsrch->matchedStart = USEARCH_DONE;
    strsrch->matchedLength = 0;
    return USEARCH_DONE;
}

OHOS_ICU_EXPORT int32_t usearch_last(UStringSearch* strsrch, UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return USEARCH_DONE;
    }
    if (!strsrch || !strsrch->text || !strsrch->pattern) {
        *status = U_ILLEGAL_ARGUMENT_ERROR;
        return USEARCH_DONE;
    }

    int32_t patLen = strsrch->patternLength;
    int32_t textLen = strsrch->textLength;
    if (patLen == 0) {
        strsrch->matchedStart = textLen;
        strsrch->matchedLength = 0;
        return textLen;
    }
    if (patLen > textLen) {
        strsrch->matchedStart = USEARCH_DONE;
        strsrch->matchedLength = 0;
        return USEARCH_DONE;
    }

    for (int32_t i = textLen - patLen; i >= 0; --i) {
        if (ohos_is_trail_surrogate_pair(strsrch->text, i)) {
            continue;
        }
        if (ohos_window_matches(strsrch->collator, strsrch->text + i, patLen, strsrch->pattern, patLen)) {
            strsrch->matchedStart = i;
            strsrch->matchedLength = patLen;
            return i;
        }
    }

    strsrch->matchedStart = USEARCH_DONE;
    strsrch->matchedLength = 0;
    return USEARCH_DONE;
}

OHOS_ICU_EXPORT int32_t usearch_getMatchedLength(const UStringSearch* strsrch) {
    if (!strsrch) {
        return 0;
    }
    return strsrch->matchedLength;
}

OHOS_ICU_EXPORT const UBreakIterator* usearch_getBreakIterator(const UStringSearch* strsrch) {
    if (!strsrch) {
        return NULL;
    }
    return strsrch->breakiter;
}

/* ========================================================================= */
/* 18-19. ISO-4217 Currency lookup: ucurr_forLocale, ucurr_getName           */
/* ========================================================================= */

typedef struct {
    uint32_t countryKey;
    const char* iso;
} CountryCurrencyEntry;

static const CountryCurrencyEntry kCountryCurrencies[] = {
    {OHOS_CC2('C','N'), "CNY"},
    {OHOS_CC2('T','W'), "TWD"},
    {OHOS_CC2('H','K'), "HKD"},
    {OHOS_CC2('M','O'), "MOP"},
    {OHOS_CC2('U','S'), "USD"},
    {OHOS_CC2('G','B'), "GBP"},
    {OHOS_CC2('J','P'), "JPY"},
    {OHOS_CC2('K','R'), "KRW"},
    {OHOS_CC2('D','E'), "EUR"},
    {OHOS_CC2('F','R'), "EUR"},
    {OHOS_CC2('I','T'), "EUR"},
    {OHOS_CC2('E','S'), "EUR"},
    {OHOS_CC2('N','L'), "EUR"},
    {OHOS_CC2('B','E'), "EUR"},
    {OHOS_CC2('A','T'), "EUR"},
    {OHOS_CC2('P','T'), "EUR"},
    {OHOS_CC2('F','I'), "EUR"},
    {OHOS_CC2('I','E'), "EUR"},
    {OHOS_CC2('G','R'), "EUR"},
    {OHOS_CC2('L','U'), "EUR"},
    {OHOS_CC2('S','K'), "EUR"},
    {OHOS_CC2('S','I'), "EUR"},
    {OHOS_CC2('E','E'), "EUR"},
    {OHOS_CC2('L','V'), "EUR"},
    {OHOS_CC2('L','T'), "EUR"},
    {OHOS_CC2('M','T'), "EUR"},
    {OHOS_CC2('C','Y'), "EUR"},
    {OHOS_CC2('H','R'), "EUR"},
    {OHOS_CC2('C','A'), "CAD"},
    {OHOS_CC2('A','U'), "AUD"},
    {OHOS_CC2('S','G'), "SGD"},
    {OHOS_CC2('R','U'), "RUB"},
    {OHOS_CC2('I','N'), "INR"},
    {OHOS_CC2('B','R'), "BRL"},
    {OHOS_CC2('C','H'), "CHF"},
    {OHOS_CC2('S','E'), "SEK"},
    {OHOS_CC2('N','O'), "NOK"},
    {OHOS_CC2('D','K'), "DKK"},
    {OHOS_CC2('M','X'), "MXN"},
    {OHOS_CC2('Z','A'), "ZAR"},
    {OHOS_CC2('T','R'), "TRY"},
    {OHOS_CC2('S','A'), "SAR"},
    {OHOS_CC2('A','E'), "AED"},
};

/* Static UTF-16 currency symbols & names (zero heap allocation) */
static const UChar kSymCNY[] = {0x00A5, 0};                      /* ¥ */
static const UChar kSymTWD[] = {'N', 'T', '$', 0};               /* NT$ */
static const UChar kSymHKD[] = {'H', 'K', '$', 0};               /* HK$ */
static const UChar kSymMOP[] = {'M', 'O', 'P', '$', 0};          /* MOP$ */
static const UChar kSymUSD[] = {'$', 0};                         /* $ */
static const UChar kSymGBP[] = {0x00A3, 0};                      /* £ */
static const UChar kSymJPY[] = {0x00A5, 0};                      /* ¥ */
static const UChar kSymKRW[] = {0x20A9, 0};                      /* ₩ */
static const UChar kSymEUR[] = {0x20AC, 0};                      /* € */
static const UChar kSymCAD[] = {'C', 'A', '$', 0};               /* CA$ */
static const UChar kSymAUD[] = {'A', '$', 0};                    /* A$ */
static const UChar kSymSGD[] = {'S', '$', 0};                    /* S$ */
static const UChar kSymRUB[] = {0x20BD, 0};                      /* ₽ */
static const UChar kSymINR[] = {0x20B9, 0};                      /* ₹ */
static const UChar kSymBRL[] = {'R', '$', 0};                    /* R$ */
static const UChar kSymCHF[] = {'C', 'H', 'F', 0};               /* CHF */
static const UChar kSymKR[]  = {'k', 'r', 0};                    /* kr */
static const UChar kSymMXN[] = {'M', 'X', '$', 0};               /* MX$ */
static const UChar kSymZAR[] = {'R', 0};                         /* R */
static const UChar kSymTRY[] = {0x20BA, 0};                      /* ₺ */
static const UChar kSymSAR[] = {'S', 'A', 'R', 0};               /* SAR */
static const UChar kSymAED[] = {'A', 'E', 'D', 0};               /* AED */

static const UChar kZhCNY[] = {0x4EBA, 0x6C11, 0x5E01, 0};       /* 人民币 */
static const UChar kZhTWD[] = {0x65B0, 0x53F0, 0x5E01, 0};       /* 新台币 */
static const UChar kZhHKD[] = {0x6E2F, 0x5143, 0};               /* 港元 */
static const UChar kZhMOP[] = {0x6FB3, 0x95E8, 0x5143, 0};       /* 澳门元 */
static const UChar kZhUSD[] = {0x7F8E, 0x5143, 0};               /* 美元 */
static const UChar kZhGBP[] = {0x82F1, 0x9551, 0};               /* 英镑 */
static const UChar kZhJPY[] = {0x65E5, 0x5143, 0};               /* 日元 */
static const UChar kZhKRW[] = {0x97E9, 0x5143, 0};               /* 韩元 */
static const UChar kZhEUR[] = {0x6B27, 0x5143, 0};               /* 欧元 */
static const UChar kZhCAD[] = {0x52A0, 0x5143, 0};               /* 加元 */
static const UChar kZhAUD[] = {0x6FB3, 0x5143, 0};               /* 澳元 */
static const UChar kZhSGD[] = {0x65B0, 0x52A0, 0x5761, 0x5143, 0}; /* 新加坡元 */
static const UChar kZhRUB[] = {0x4FC4, 0x7F57, 0x65AF, 0x5362, 0x5E03, 0}; /* 俄罗斯卢布 */
static const UChar kZhINR[] = {0x5370, 0x5EA6, 0x5362, 0x6BD4, 0}; /* 印度卢比 */
static const UChar kZhBRL[] = {0x5DF4, 0x897F, 0x96F7, 0x4E9A, 0x5C14, 0}; /* 巴西雷亚尔 */
static const UChar kZhCHF[] = {0x745E, 0x58EB, 0x6CD5, 0x90CE, 0}; /* 瑞士法郎 */
static const UChar kZhSEK[] = {0x745E, 0x5178, 0x514B, 0x6717, 0}; /* 瑞典克朗 */
static const UChar kZhNOK[] = {0x632A, 0x5A01, 0x514B, 0x6717, 0}; /* 挪威克朗 */
static const UChar kZhDKK[] = {0x4E39, 0x9EA6, 0x514B, 0x6717, 0}; /* 丹麦克朗 */
static const UChar kZhMXN[] = {0x58A8, 0x897F, 0x54E5, 0x6BD4, 0x7D22, 0}; /* 墨西哥比索 */
static const UChar kZhZAR[] = {0x5357, 0x975E, 0x5170, 0x7279, 0}; /* 南非兰特 */
static const UChar kZhTRY[] = {0x571F, 0x8033, 0x5176, 0x91CC, 0x62C9, 0}; /* 土耳其里拉 */
static const UChar kZhSAR[] = {0x6C99, 0x7279, 0x91CC, 0x4E9A, 0x5C14, 0}; /* 沙特里亚尔 */
static const UChar kZhAED[] = {0x963F, 0x8054, 0x914B, 0x8FEA, 0x62C9, 0x59C6, 0}; /* 阿联酋迪拉姆 */

static const UChar kEnCNY[] = {'C','h','i','n','e','s','e',' ','Y','u','a','n',0};
static const UChar kEnTWD[] = {'N','e','w',' ','T','a','i','w','a','n',' ','D','o','l','l','a','r',0};
static const UChar kEnHKD[] = {'H','o','n','g',' ','K','o','n','g',' ','D','o','l','l','a','r',0};
static const UChar kEnMOP[] = {'M','a','c','a','n','e','s','e',' ','P','a','t','a','c','a',0};
static const UChar kEnUSD[] = {'U','S',' ','D','o','l','l','a','r',0};
static const UChar kEnGBP[] = {'B','r','i','t','i','s','h',' ','P','o','u','n','d',0};
static const UChar kEnJPY[] = {'J','a','p','a','n','e','s','e',' ','Y','e','n',0};
static const UChar kEnKRW[] = {'S','o','u','t','h',' ','K','o','r','e','a','n',' ','W','o','n',0};
static const UChar kEnEUR[] = {'E','u','r','o',0};
static const UChar kEnCAD[] = {'C','a','n','a','d','i','a','n',' ','D','o','l','l','a','r',0};
static const UChar kEnAUD[] = {'A','u','s','t','r','a','l','i','a','n',' ','D','o','l','l','a','r',0};
static const UChar kEnSGD[] = {'S','i','n','g','a','p','o','r','e',' ','D','o','l','l','a','r',0};
static const UChar kEnRUB[] = {'R','u','s','s','i','a','n',' ','R','u','b','l','e',0};
static const UChar kEnINR[] = {'I','n','d','i','a','n',' ','R','u','p','e','e',0};
static const UChar kEnBRL[] = {'B','r','a','z','i','l','i','a','n',' ','R','e','a','l',0};
static const UChar kEnCHF[] = {'S','w','i','s','s',' ','F','r','a','n','c',0};
static const UChar kEnSEK[] = {'S','w','e','d','i','s','h',' ','K','r','o','n','a',0};
static const UChar kEnNOK[] = {'N','o','r','w','e','g','i','a','n',' ','K','r','o','n','e',0};
static const UChar kEnDKK[] = {'D','a','n','i','s','h',' ','K','r','o','n','e',0};
static const UChar kEnMXN[] = {'M','e','x','i','c','a','n',' ','P','e','s','o',0};
static const UChar kEnZAR[] = {'S','o','u','t','h',' ','A','f','r','i','c','a','n',' ','R','a','n','d',0};
static const UChar kEnTRY[] = {'T','u','r','k','i','s','h',' ','L','i','r','a',0};
static const UChar kEnSAR[] = {'S','a','u','d','i',' ','R','i','y','a','l',0};
static const UChar kEnAED[] = {'U','A','E',' ','D','i','r','h','a','m',0};

typedef struct {
    uint32_t isoKey;
    const UChar* symbol;
    const UChar* zhName;
    const UChar* enName;
} CurrencyMetadata;

static const CurrencyMetadata kCurrencyMetadata[] = {
    {OHOS_CC3('C','N','Y'), kSymCNY, kZhCNY, kEnCNY},
    {OHOS_CC3('T','W','D'), kSymTWD, kZhTWD, kEnTWD},
    {OHOS_CC3('H','K','D'), kSymHKD, kZhHKD, kEnHKD},
    {OHOS_CC3('M','O','P'), kSymMOP, kZhMOP, kEnMOP},
    {OHOS_CC3('U','S','D'), kSymUSD, kZhUSD, kEnUSD},
    {OHOS_CC3('G','B','P'), kSymGBP, kZhGBP, kEnGBP},
    {OHOS_CC3('J','P','Y'), kSymJPY, kZhJPY, kEnJPY},
    {OHOS_CC3('K','R','W'), kSymKRW, kZhKRW, kEnKRW},
    {OHOS_CC3('E','U','R'), kSymEUR, kZhEUR, kEnEUR},
    {OHOS_CC3('C','A','D'), kSymCAD, kZhCAD, kEnCAD},
    {OHOS_CC3('A','U','D'), kSymAUD, kZhAUD, kEnAUD},
    {OHOS_CC3('S','G','D'), kSymSGD, kZhSGD, kEnSGD},
    {OHOS_CC3('R','U','B'), kSymRUB, kZhRUB, kEnRUB},
    {OHOS_CC3('I','N','R'), kSymINR, kZhINR, kEnINR},
    {OHOS_CC3('B','R','L'), kSymBRL, kZhBRL, kEnBRL},
    {OHOS_CC3('C','H','F'), kSymCHF, kZhCHF, kEnCHF},
    {OHOS_CC3('S','E','K'), kSymKR,  kZhSEK, kEnSEK},
    {OHOS_CC3('N','O','K'), kSymKR,  kZhNOK, kEnNOK},
    {OHOS_CC3('D','K','K'), kSymKR,  kZhDKK, kEnDKK},
    {OHOS_CC3('M','X','N'), kSymMXN, kZhMXN, kEnMXN},
    {OHOS_CC3('Z','A','R'), kSymZAR, kZhZAR, kEnZAR},
    {OHOS_CC3('T','R','Y'), kSymTRY, kZhTRY, kEnTRY},
    {OHOS_CC3('S','A','R'), kSymSAR, kZhSAR, kEnSAR},
    {OHOS_CC3('A','E','D'), kSymAED, kZhAED, kEnAED},
};

OHOS_ICU_EXPORT int32_t ucurr_forLocale(
    const char* locale,
    UChar* buff,
    int32_t buffCapacity,
    UErrorCode* ec) {
    if (!ec || U_FAILURE(*ec)) {
        return 0;
    }

    char lang[16];
    char country[16];
    ohos_extract_locale_parts(locale, lang, country);

    const char* iso = "USD";
    uint32_t key = ohos_pack_upper2(country);
    if (key != 0) {
        size_t count = sizeof(kCountryCurrencies) / sizeof(kCountryCurrencies[0]);
        for (size_t i = 0; i < count; ++i) {
            if (kCountryCurrencies[i].countryKey == key) {
                iso = kCountryCurrencies[i].iso;
                break;
            }
        }
    }

    return ohos_write_ascii_to_uchar(iso, buff, buffCapacity, ec);
}

OHOS_ICU_EXPORT const UChar* ucurr_getName(
    const UChar* currency,
    const char* locale,
    int32_t nameStyle,
    UBool* isChoiceFormat,
    int32_t* len,
    UErrorCode* ec) {
    if (isChoiceFormat) {
        *isChoiceFormat = 0;
    }
    if (!ec || U_FAILURE(*ec)) {
        if (len) {
            *len = 0;
        }
        return NULL;
    }
    if (!currency) {
        *ec = U_ILLEGAL_ARGUMENT_ERROR;
        if (len) {
            *len = 0;
        }
        return NULL;
    }

    uint32_t isoKey = 0;
    if (currency[0] != 0 && currency[1] != 0 && currency[2] != 0 && currency[3] == 0) {
        isoKey = OHOS_CC3(
            toupper((unsigned char)(currency[0] & 0xFF)),
            toupper((unsigned char)(currency[1] & 0xFF)),
            toupper((unsigned char)(currency[2] & 0xFF)));
    }

    int isZh = 0;
    if (nameStyle == UCURR_LONG_NAME && locale != NULL && locale[0] != '\0') {
        char lang[16];
        char country[16];
        ohos_extract_locale_parts(locale, lang, country);
        isZh = ohos_ascii_ieq(lang, "zh");
    }

    if (isoKey != 0) {
        size_t count = sizeof(kCurrencyMetadata) / sizeof(kCurrencyMetadata[0]);
        for (size_t i = 0; i < count; ++i) {
            if (kCurrencyMetadata[i].isoKey == isoKey) {
                const UChar* result = (nameStyle == UCURR_LONG_NAME)
                    ? (isZh ? kCurrencyMetadata[i].zhName : kCurrencyMetadata[i].enName)
                    : kCurrencyMetadata[i].symbol;
                if (len) {
                    *len = ohos_utf16_len(result);
                }
                return result;
            }
        }
    }

    /* Fallback: echo currency code as-is or default USD symbol */
    int32_t cLen = ohos_utf16_len(currency);
    if (cLen > 0) {
        if (len) {
            *len = cLen;
        }
        return currency;
    }
    if (len) {
        *len = 1;
    }
    return kSymUSD;
}

/* ========================================================================= */
/* 20-22. DateTime pattern generator: udatpg_open, close, getBestPattern     */
/* ========================================================================= */

enum {
    OHOS_DTPG_ZH = 1u << 0,
    OHOS_DTPG_JA = 1u << 1,
    OHOS_DTPG_KO = 1u << 2,
    OHOS_DTPG_US = 1u << 3
};

struct UDateTimePatternGenerator {
    uint32_t flags;
};

/* CJK UTF-16 date patterns */
static const UChar kPatZhYMd[]        = {'y', 0x5E74, 'M', 0x6708, 'd', 0x65E5, 0};                             /* y年M月d日 */
static const UChar kPatZhYMdEEEE[]    = {'y', 0x5E74, 'M', 0x6708, 'd', 0x65E5, 'E', 'E', 'E', 'E', 0};         /* y年M月d日EEEE */
static const UChar kPatZhYMdE[]       = {'y', 0x5E74, 'M', 0x6708, 'd', 0x65E5, 'E', 0};                        /* y年M月d日E */
static const UChar kPatZhYM[]         = {'y', 0x5E74, 'M', 0x6708, 0};                                          /* y年M月 */
static const UChar kPatZhMd[]         = {'M', 0x6708, 'd', 0x65E5, 0};                                          /* M月d日 */
static const UChar kPatZhMdE[]        = {'M', 0x6708, 'd', 0x65E5, 'E', 0};                                     /* M月d日E */
static const UChar kPatZhMdEEEE[]     = {'M', 0x6708, 'd', 0x65E5, 'E', 'E', 'E', 'E', 0};                      /* M月d日EEEE */

static const UChar kPatKoYMdShort[]   = {'y', '.', ' ', 'M', '.', ' ', 'd', '.', 0};                             /* y. M. d. */
static const UChar kPatKoYMd[]        = {'y', 0xB144, ' ', 'M', 0xC6D4, ' ', 'd', 0xC77C, 0};                   /* y년 M월 d일 */
static const UChar kPatKoYMdEEEE[]    = {'y', 0xB144, ' ', 'M', 0xC6D4, ' ', 'd', 0xC77C, ' ', 'E', 'E', 'E', 'E', 0}; /* y년 M월 d일 EEEE */
static const UChar kPatKoYM[]         = {'y', 0xB144, ' ', 'M', 0xC6D4, 0};                                     /* y년 M월 */
static const UChar kPatKoMd[]         = {'M', 0xC6D4, ' ', 'd', 0xC77C, 0};                                     /* M월 d일 */

OHOS_ICU_EXPORT UDateTimePatternGenerator* udatpg_open(
    const char* locale,
    UErrorCode* pErrorCode) {
    if (!pErrorCode || U_FAILURE(*pErrorCode)) {
        return NULL;
    }
    UDateTimePatternGenerator* dtpg =
        (UDateTimePatternGenerator*)calloc(1, sizeof(UDateTimePatternGenerator));
    if (!dtpg) {
        *pErrorCode = U_MEMORY_ALLOCATION_ERROR;
        return NULL;
    }
    char lang[16];
    char country[16];
    ohos_extract_locale_parts(locale, lang, country);
    uint32_t flags = 0;
    if (ohos_ascii_ieq(lang, "zh")) flags |= OHOS_DTPG_ZH;
    else if (ohos_ascii_ieq(lang, "ja")) flags |= OHOS_DTPG_JA;
    else if (ohos_ascii_ieq(lang, "ko")) flags |= OHOS_DTPG_KO;
    if (ohos_pack_upper2(country) == OHOS_CC2('U', 'S')) flags |= OHOS_DTPG_US;
    dtpg->flags = flags;
    return dtpg;
}

OHOS_ICU_EXPORT void udatpg_close(UDateTimePatternGenerator* dtpg) {
    free(dtpg);
}

OHOS_ICU_EXPORT int32_t udatpg_getBestPattern(
    UDateTimePatternGenerator* dtpg,
    const UChar* skeleton,
    int32_t length,
    UChar* bestPattern,
    int32_t capacity,
    UErrorCode* pErrorCode) {
    if (!pErrorCode || U_FAILURE(*pErrorCode)) {
        return 0;
    }
    if (!dtpg || !skeleton) {
        *pErrorCode = U_ILLEGAL_ARGUMENT_ERROR;
        return 0;
    }

    int32_t skelLen = length < 0 ? ohos_utf16_len(skeleton) : length;
    char skel[64];
    int32_t copyLen = skelLen < (int32_t)sizeof(skel) - 1 ? skelLen : (int32_t)sizeof(skel) - 1;
    for (int32_t i = 0; i < copyLen; ++i) {
        skel[i] = (char)(skeleton[i] <= 0x7F ? skeleton[i] : '?');
    }
    skel[copyLen] = '\0';

    int isZh = (dtpg->flags & OHOS_DTPG_ZH) != 0;
    int isJa = (dtpg->flags & OHOS_DTPG_JA) != 0;
    int isKo = (dtpg->flags & OHOS_DTPG_KO) != 0;
    int isUs = (dtpg->flags & OHOS_DTPG_US) != 0;

    /* Time-only skeletons */
    if (strcmp(skel, "Hm") == 0 || strcmp(skel, "HHmm") == 0) {
        return ohos_write_ascii_to_uchar(isJa ? "H:mm" : "HH:mm", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "Hms") == 0 || strcmp(skel, "HHmmss") == 0) {
        return ohos_write_ascii_to_uchar(isJa ? "H:mm:ss" : "HH:mm:ss", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "jm") == 0 || strcmp(skel, "hm") == 0) {
        if (isUs) {
            return ohos_write_ascii_to_uchar("h:mm a", bestPattern, capacity, pErrorCode);
        }
        if (isKo) {
            return ohos_write_ascii_to_uchar("a h:mm", bestPattern, capacity, pErrorCode);
        }
        return ohos_write_ascii_to_uchar(isJa ? "H:mm" : "HH:mm", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "jms") == 0 || strcmp(skel, "hms") == 0) {
        if (isUs) {
            return ohos_write_ascii_to_uchar("h:mm:ss a", bestPattern, capacity, pErrorCode);
        }
        if (isKo) {
            return ohos_write_ascii_to_uchar("a h:mm:ss", bestPattern, capacity, pErrorCode);
        }
        return ohos_write_ascii_to_uchar(isJa ? "H:mm:ss" : "HH:mm:ss", bestPattern, capacity, pErrorCode);
    }

    /* Chinese & Japanese date skeletons */
    if (isZh || isJa) {
        if (strcmp(skel, "yMd") == 0 || strcmp(skel, "yMMMd") == 0 || strcmp(skel, "yMMMMd") == 0) {
            return ohos_write_uchar_output(kPatZhYMd, OHOS_UCHAR_LIT_LEN(kPatZhYMd), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMMEEEEd") == 0 || strcmp(skel, "yMMMEEEEd") == 0) {
            return ohos_write_uchar_output(kPatZhYMdEEEE, OHOS_UCHAR_LIT_LEN(kPatZhYMdEEEE), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMEd") == 0 || strcmp(skel, "yMEd") == 0) {
            return ohos_write_uchar_output(kPatZhYMdE, OHOS_UCHAR_LIT_LEN(kPatZhYMdE), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yM") == 0 || strcmp(skel, "yMMM") == 0 || strcmp(skel, "yMMMM") == 0) {
            return ohos_write_uchar_output(kPatZhYM, OHOS_UCHAR_LIT_LEN(kPatZhYM), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "Md") == 0 || strcmp(skel, "MMMd") == 0 || strcmp(skel, "MMMMd") == 0) {
            return ohos_write_uchar_output(kPatZhMd, OHOS_UCHAR_LIT_LEN(kPatZhMd), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "MEd") == 0 || strcmp(skel, "MMMEd") == 0) {
            return ohos_write_uchar_output(kPatZhMdE, OHOS_UCHAR_LIT_LEN(kPatZhMdE), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "MMMMEEEEd") == 0) {
            return ohos_write_uchar_output(kPatZhMdEEEE, OHOS_UCHAR_LIT_LEN(kPatZhMdEEEE), bestPattern, capacity, pErrorCode);
        }
    }

    /* Korean date skeletons */
    if (isKo) {
        if (strcmp(skel, "yMd") == 0) {
            return ohos_write_uchar_output(kPatKoYMdShort, OHOS_UCHAR_LIT_LEN(kPatKoYMdShort), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMd") == 0 || strcmp(skel, "yMMMMd") == 0) {
            return ohos_write_uchar_output(kPatKoYMd, OHOS_UCHAR_LIT_LEN(kPatKoYMd), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMMEEEEd") == 0 || strcmp(skel, "yMMMEd") == 0) {
            return ohos_write_uchar_output(kPatKoYMdEEEE, OHOS_UCHAR_LIT_LEN(kPatKoYMdEEEE), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yM") == 0 || strcmp(skel, "yMMM") == 0 || strcmp(skel, "yMMMM") == 0) {
            return ohos_write_uchar_output(kPatKoYM, OHOS_UCHAR_LIT_LEN(kPatKoYM), bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "Md") == 0 || strcmp(skel, "MMMd") == 0 || strcmp(skel, "MMMMd") == 0) {
            return ohos_write_uchar_output(kPatKoMd, OHOS_UCHAR_LIT_LEN(kPatKoMd), bestPattern, capacity, pErrorCode);
        }
    }

    /* US date skeletons */
    if (isUs) {
        if (strcmp(skel, "yMd") == 0) {
            return ohos_write_ascii_to_uchar("M/d/y", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMd") == 0) {
            return ohos_write_ascii_to_uchar("MMM d, y", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMMd") == 0) {
            return ohos_write_ascii_to_uchar("MMMM d, y", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMMEEEEd") == 0) {
            return ohos_write_ascii_to_uchar("EEEE, MMMM d, y", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yM") == 0) {
            return ohos_write_ascii_to_uchar("M/y", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMM") == 0) {
            return ohos_write_ascii_to_uchar("MMM y", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "yMMMM") == 0) {
            return ohos_write_ascii_to_uchar("MMMM y", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "Md") == 0) {
            return ohos_write_ascii_to_uchar("M/d", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "MMMd") == 0) {
            return ohos_write_ascii_to_uchar("MMM d", bestPattern, capacity, pErrorCode);
        }
        if (strcmp(skel, "MMMMd") == 0) {
            return ohos_write_ascii_to_uchar("MMMM d", bestPattern, capacity, pErrorCode);
        }
    }

    /* ISO / EU / default date skeletons */
    if (strcmp(skel, "yMd") == 0) {
        return ohos_write_ascii_to_uchar("d/M/y", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "yMMMd") == 0) {
        return ohos_write_ascii_to_uchar("d MMM y", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "yMMMMd") == 0) {
        return ohos_write_ascii_to_uchar("d MMMM y", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "yMMMMEEEEd") == 0) {
        return ohos_write_ascii_to_uchar("EEEE, d MMMM y", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "yM") == 0) {
        return ohos_write_ascii_to_uchar("M/y", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "yMMM") == 0) {
        return ohos_write_ascii_to_uchar("MMM y", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "yMMMM") == 0) {
        return ohos_write_ascii_to_uchar("MMMM y", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "Md") == 0) {
        return ohos_write_ascii_to_uchar("d/M", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "MMMd") == 0) {
        return ohos_write_ascii_to_uchar("d MMM", bestPattern, capacity, pErrorCode);
    }
    if (strcmp(skel, "MMMMd") == 0) {
        return ohos_write_ascii_to_uchar("d MMMM", bestPattern, capacity, pErrorCode);
    }

    /* Unrecognized skeleton: return skeleton verbatim */
    return ohos_write_uchar_output(skeleton, skelLen, bestPattern, capacity, pErrorCode);
}

/* ========================================================================= */
/* 23. Measurement system: ulocdata_getMeasurementSystem                     */
/* ========================================================================= */

OHOS_ICU_EXPORT UMeasurementSystem ulocdata_getMeasurementSystem(
    const char* localeID,
    UErrorCode* status) {
    if (!status || U_FAILURE(*status)) {
        return UMS_SI;
    }

    char lang[16];
    char country[16];
    ohos_extract_locale_parts(localeID, lang, country);

    uint32_t cKey = ohos_pack_upper2(country);
    if (cKey == OHOS_CC2('U', 'S') ||
        cKey == OHOS_CC2('L', 'R') ||
        cKey == OHOS_CC2('M', 'M')) {
        return UMS_US;
    }
    if (cKey == OHOS_CC2('G', 'B')) {
        return UMS_UK;
    }
    return UMS_SI;
}

/* ========================================================================= */
/* 24-28. Resource bundle safe stubs: ures_*                                 */
/* ========================================================================= */

OHOS_ICU_EXPORT UResourceBundle* ures_open(
    const char* packageName,
    const char* locale,
    UErrorCode* status) {
    (void)packageName;
    (void)locale;
    if (status && U_SUCCESS(*status)) {
        *status = U_MISSING_RESOURCE_ERROR;
    }
    return NULL;
}

OHOS_ICU_EXPORT void ures_close(UResourceBundle* resourceBundle) {
    (void)resourceBundle;
}

OHOS_ICU_EXPORT UResourceBundle* ures_getByKey(
    const UResourceBundle* resourceBundle,
    const char* key,
    UResourceBundle* fillIn,
    UErrorCode* status) {
    (void)resourceBundle;
    (void)key;
    (void)fillIn;
    if (status && U_SUCCESS(*status)) {
        *status = U_MISSING_RESOURCE_ERROR;
    }
    return NULL;
}

OHOS_ICU_EXPORT int32_t ures_getSize(const UResourceBundle* resourceBundle) {
    (void)resourceBundle;
    return 0;
}

OHOS_ICU_EXPORT const UChar* ures_getStringByIndex(
    const UResourceBundle* resourceBundle,
    int32_t indexS,
    int32_t* len,
    UErrorCode* status) {
    (void)resourceBundle;
    (void)indexS;
    if (len) {
        *len = 0;
    }
    if (status && U_SUCCESS(*status)) {
        *status = U_MISSING_RESOURCE_ERROR;
    }
    return NULL;
}
