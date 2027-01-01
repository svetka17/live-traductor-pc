"""Targeted checks, not a general semantic equivalence test. Synthetic cases only."""
import re


def defects(lang, text, russian=False):
    t = " ".join(text.casefold().replace("ё","е").split())
    if russian:
        expected = {
            "negative_action_object": r"\bне (?:нужно |следует )?(?:удаля\w*|удалить|стира\w*) (?:эту |свою |резервную |запасную ){0,2}копи\w*",
            "files": r"\b(?:17|семнадцат\w*) файл\w*",
            "users": r"\b(?:7|семь|семи|семью) пользовател\w*",
            "SQL_Server": r"\bsql server\b", "Python": r"\bpython\b",
        }
        if lang == "en":
            expected.update(database=r"баз\w* данных", restart=r"перезапу\w* (?:служб|сервис)")
        else:
            expected.update(ana=r"\bан+а\b", stored=r"(?:сохрани|помести|размести)\w* [^.]{0,35}сервер",
                            originals=r"(?:оригинальн\w*|исходн\w*) документ|оригинал\w* документ")
        invented = r"\b(?:стран[еыау]|городе|москве|разметк\w*|дебат\w*)\b"
    elif lang == "es":
        expected = dict(negative_action_object=r"\bno borres la copia\b", files=r"\b(?:17|diecisiete) archivos\b",
                        users=r"\b(?:7|siete) usuarios\b", SQL_Server=r"\bsql server\b", Python=r"\bpython\b",
                        ana=r"\bana\b", stored=r"\bla guard[óo] en el servidor\b",
                        originals=r"documentos originales")
        invented = r"\b(?:país|ciudad|madrid)\b"
    else:
        expected = dict(negative_action_object=r"\b(?:do not|don't) delete the back[ -]?up\b",
                        files=r"\b(?:17|seventeen) files\b", users=r"\b(?:7|seven) users\b",
                        SQL_Server=r"\bsql server\b", Python=r"\bpython\b",
                        database=r"\bdatabase\b", restart=r"\brestart the service\b")
        invented = r"\b(?:country|markup|debates|city)\b"
    bad = [key for key, pattern in expected.items() if not re.search(pattern, t)]
    if re.search(invented, t) or set(re.findall(r"\b\d+\b",t)) - {"17","7"}:
        bad.append("extra_fact")
    for key in ("files","users","negative_action_object"):
        if len(re.findall(expected[key], t)) > 1:
            bad.append("repeat_"+key)
    return bad


def vector_defects(text):
    # One invented multi-clause probe, independent of the audio fixture.
    t = " ".join(text.casefold().replace("ё", "е").split())
    expected = {
        "index": r"(?:загруж|загрузи|чита)\w* [^.]{0,20}индекс",
        "term": r"\bword2vec\b",
        "comparison": r"(?:сравн|сопостав)\w* [^.]{0,36}вектор",
        "tail": r"(?:сохран|запис)\w* [^.]{0,20}результат\w* [^.]{0,20}файл",
    }
    return ["vector_" + name for name, pattern in expected.items() if not re.search(pattern, t)]


def check(label, lang, text, russian=False):
    bad = defects(lang, text, russian)
    print("MEANING",label,"REVIEW "+",".join(bad) if bad else "matched",flush=True)
    return bad


if __name__ == "__main__":
    from fixtures import EN,ES
    for lang, lines in (("en",EN),("es",ES)):
        text=". ".join(row[0] for row in lines)
        assert not defects(lang,text)
    assert "negative_action_object" in defects("en","Do not delete the markup")
    assert "negative_action_object" in defects("es","No guardes la copia")
    assert "negative_action_object" in defects("es","Борис, копия", True)
    assert "extra_fact" in defects("en","В стране насчитывается 17 файлов и 7 пользователей",True)
    assert "extra_fact" not in defects("en","Есть 17 файлов и 7 пользователей",True)
    assert {"users","files"} <= set(defects("en","7 файлов и 17 пользователей",True))
    assert "repeat_files" in defects("es","17 файлов и 17 файлов",True)
    start = "Сценарий загружает индекс"
    mid = ", сравнивает векторы Word2Vec"
    tail = " и сохраняет результат в файл."
    assert not vector_defects(start + mid + tail)
    assert set(vector_defects(start + tail)) == {"vector_term", "vector_comparison"}
    assert vector_defects(start + mid) == ["vector_tail"]
    assert vector_defects(start + mid.replace("Word2Vec", "модели") + tail) == ["vector_term"]
    print("PASS independent missing term, clause and final action")
    print("PASS negative action, object, counts, repetitions and added fact sentinels")
