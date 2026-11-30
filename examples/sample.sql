-- Example session (run with: DataBaseModel <database-dir> -f examples/sample.sql)

CREATE TABLE Sample(Id:int, Name:string(50), BirthDate:date default '01.01.2022');

INSERT INTO Sample(Id, Name) VALUES (1, 'Иван');
INSERT INTO Sample(Id, Name, BirthDate) VALUES (2, 'Ангел', '01.01.2024');
INSERT INTO Sample VALUES (3, 'Мария', '15.03.1999'), (4, 'Петър', '20.10.2010'), (5, 'Георги', '01.02.2003'),
                          (6, 'Мария', '07.07.1988');

GET ROW 1,2 FROM Sample;

SELECT Name, BirthDate FROM Sample WHERE Id <> 5 AND BirthDate > '01.01.2000';
SELECT DISTINCT Name FROM Sample ORDER BY Name DESC;
SELECT * FROM Sample WHERE NOT (Id > 2 AND Id < 6) OR Name = 'Георги' ORDER BY BirthDate;

CREATE INDEX SampleId ON Sample (Id);
EXPLAIN SELECT * FROM Sample WHERE Id >= 2 AND Id < 5;
SELECT * FROM Sample WHERE Id >= 2 AND Id < 5;

DELETE FROM Sample ROW 1;
DELETE FROM Sample WHERE Id <> 5 AND BirthDate > '01.01.2005';
INSERT INTO Sample(Id, Name) VALUES (7, 'Нов');

TABLEINFO Sample;
CHECK;
